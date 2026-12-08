/**
 * Task 145: two DIFFERENT attachments of one name in one email (here two `Exhibit.pdf`).
 *
 * The server lists how many saved attachment documents of each name it holds (`savedAttachmentCounts`). The pane marks by
 * count: all saved when the count reaches the number of attachments of that name, unsaved at 0, and in between BOTH stay
 * tickable with one line "1 of 2 files named Exhibit.pdf is already saved". Without counts (an older server) the marks are
 * the name marks of task 141, unchanged.
 *
 * - Saved email: partial → both tickable + the note; ticking only the second and Save sends only that one, named by file name
 *   and the SHA-256 of ITS bytes (the first picture is never read).
 * - First save: ticking only the second sends only its id (`email.selectedAttachments`).
 *
 * Real SaveFlow + real useSaveFlow + the REAL capture over a fake reader; only fetch, SSE, the Profile section and the picker
 * are doubled.
 */
import { createHash, webcrypto } from 'crypto';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { SaveFlow } from '../SaveFlow';
import { EmailContentCaptureContext, type CaptureEmailContent } from '../../hooks/emailContentCaptureContext';
import {
  captureEmailContent,
  type EmailContentCapture,
  type EmailContentReader,
} from '../../services/emailContentCapture';
import type { DocumentIdentityState, ResolvedRelatedRecord } from '../../services/documentIdentityService';
import type { SavedAttachmentCounts } from '../../services/savedEmailAttachments';
import type { AttachmentInfo } from '@shared/adapters/types';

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

const mockFetch = jest.fn();
global.fetch = mockFetch;

// jsdom has no Web Crypto digest: Node's, so the hash in the request is the real SHA-256.
Object.defineProperty(global.crypto, 'subtle', { configurable: true, value: webcrypto.subtle });

const EML_ID = '6fb8c3fa-13c3-f111-a05c-0022482913fc';
const MATTER_ID = '22222222-2222-2222-2222-222222222222';
const NAME = 'Exhibit.pdf';
const NOTE = '1 of 2 files named Exhibit.pdf is already saved';

const pdf = (id: string, name: string): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/pdf',
  size: 20_000,
  isInline: false,
  attachmentType: 'file',
});
const ATTACHMENTS = [pdf('att-1', NAME), pdf('att-2', NAME), pdf('att-3', 'Other.pdf')];
const BYTES: Record<string, string> = { 'att-1': 'the first exhibit', 'att-2': 'the second exhibit', 'att-3': 'other' };
const sha256Of = (text: string) => createHash('sha256').update(Buffer.from(text)).digest('hex');

const FILED_RECORD: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: MATTER_ID,
  name: 'MAT-000777',
  displayName: 'Gamma Merger',
  number: 'MAT-000777',
};

const savedEmail = (names: string[], counts?: SavedAttachmentCounts): DocumentIdentityState => ({
  kind: 'resolved',
  documentId: EML_ID,
  documentName: 'RE: Discovery schedule',
  fileName: 'RE_ Discovery schedule_a1b2.eml',
  relatedRecord: FILED_RECORD,
  savedAttachmentNames: names,
  ...(counts ? { savedAttachmentCounts: counts } : {}),
});

const response = (status: number, body: unknown) => ({
  ok: status < 400,
  status,
  json: async () => body,
  text: async () => JSON.stringify(body),
});
// The server's add answer names what it is adding (`attachmentsAdded`): the pane marks those "Adding…".
const accepted = (added?: string[]) =>
  response(202, {
    ...(added ? { attachmentsAdded: added } : {}),
    jobId: 'job-145',
    statusUrl: '/api/office/jobs/job-145',
    streamUrl: '/api/office/jobs/job-145/stream',
    status: 'Queued',
    duplicate: false,
  });

const reader: EmailContentReader & { getAttachmentContent: jest.Mock } = {
  getBody: jest.fn().mockResolvedValue('<p>See attached.</p>'),
  getAttachmentContent: jest.fn(async (id: string) => ({
    content: Buffer.from(BYTES[id] ?? '').toString('base64'),
    format: 'base64' as const,
  })),
};
const capture = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>((atts, selected) =>
  captureEmailContent(reader, atts, selected)
);

function OutlookPane(props: {
  identity?: DocumentIdentityState;
  standaloneNames?: string[];
  standaloneCounts?: SavedAttachmentCounts;
}) {
  return (
    <FluentProvider theme={webLightTheme}>
      <EmailContentCaptureContext.Provider value={capture}>
        <SaveFlow
          hostType="outlook"
          itemId="AAMkADAxZWI4YzM4LWVjNTgtNDcwOC1iY2EzLTI1MTc1MGU1MmFhMQBGAAAAAAD/abc+def="
          internetMessageId="<CAF0-145@mail.example.com>"
          itemName="RE: Discovery schedule"
          senderEmail="opposing@counsel.example"
          sentDate={new Date(2026, 10, 20)}
          attachments={ATTACHMENTS}
          getAccessToken={jest.fn().mockResolvedValue('token')}
          apiBaseUrl="https://bff"
          canOpenRecord
          {...(props.identity ? { documentIdentity: props.identity } : {})}
          {...(props.standaloneNames ? { standaloneSavedAttachmentNames: props.standaloneNames } : {})}
          {...(props.standaloneCounts ? { standaloneSavedAttachmentCounts: props.standaloneCounts } : {})}
          onRetryDocumentIdentity={jest.fn()}
        />
      </EmailContentCaptureContext.Provider>
    </FluentProvider>
  );
}

const saveCalls = () => mockFetch.mock.calls.filter(([url]) => String(url).includes('/api/office/save'));
const sentBody = (index = 0) => JSON.parse(String((saveCalls()[index]![1] as RequestInit).body));
/** The rows of the two same-name attachments, in the email's order. */
const exhibitRows = () => screen.getAllByText(NAME).map(el => el.closest('[data-saved-state]') as HTMLElement);
const stateOfRows = () => exhibitRows().map(row => row.getAttribute('data-saved-state'));
/** The partial-saved notes, read from the visible element (the live region repeats announcements, so never `getByText`). */
const notes = () => screen.queryAllByTestId('attachment-partial-saved-note').map(n => n.textContent);
/** Tick by clicking the row (a click on the checkbox would bubble to the row too). */
const tickRow = (index: number) => fireEvent.click(exhibitRows()[index]!);

beforeEach(() => {
  jest.clearAllMocks();
  sessionStorage.clear();
  mockFetch.mockReset();
  mockFetch.mockImplementation(async (url: string, init?: RequestInit) =>
    String(url).includes('/api/office/save')
      ? accepted(JSON.parse(String(init?.body)).email?.savedDocumentId ? [NAME] : undefined)
      : String(url).includes('/api/office/jobs/')
        ? response(200, { jobId: 'job-145', status: 'Completed', completedPhases: [] })
        : response(200, { data: {} })
  );
});

describe('SaveFlow — a saved email with two same-name attachments (task 145, D5)', () => {
  it('one of the two saved: BOTH stay tickable and one line says "1 of 2 files named Exhibit.pdf is already saved"', () => {
    render(<OutlookPane identity={savedEmail([NAME], { [NAME]: 1 })} />);

    expect(stateOfRows()).toEqual(['unsaved', 'unsaved']);
    expect(screen.getAllByRole('checkbox', { name: `Select ${NAME}` })).toHaveLength(2);
    expect(screen.queryAllByRole('img', { name: 'Saved' })).toHaveLength(0);
    expect(notes()).toEqual([NOTE]);
    expect(screen.getByTestId('saved-bar-unsaved-attachments')).toBeInTheDocument();
  });

  it('both saved (count 2): both marked saved, no checkbox, no note, no Save', () => {
    render(<OutlookPane identity={savedEmail([NAME], { [NAME]: 2 })} />);

    expect(stateOfRows()).toEqual(['saved', 'saved']);
    expect(screen.queryByRole('checkbox', { name: `Select ${NAME}` })).toBeNull();
    expect(notes()).toEqual([]);
    expect(within(exhibitRows()[0]!).getByRole('img', { name: 'Saved' })).toBeInTheDocument();
  });

  it('none saved (count 0 / name not listed): both unsaved and tickable, no note', () => {
    render(<OutlookPane identity={savedEmail([], {})} />);

    expect(stateOfRows()).toEqual(['unsaved', 'unsaved']);
    expect(notes()).toEqual([]);
  });

  it('negative: no counts (an older server) — the name marks, exactly as before task 145: both saved, no note', () => {
    render(<OutlookPane identity={savedEmail([NAME])} />);

    expect(stateOfRows()).toEqual(['saved', 'saved']);
    expect(notes()).toEqual([]);
  });

  it('ticking only the SECOND sends only it — by name and the SHA-256 of its bytes — and reads no other attachment', async () => {
    render(<OutlookPane identity={savedEmail([NAME], { [NAME]: 1 })} />);

    tickRow(1);
    expect(screen.getAllByRole('checkbox', { name: `Select ${NAME}` })[0]).not.toBeChecked();
    expect(screen.getAllByRole('checkbox', { name: `Select ${NAME}` })[1]).toBeChecked();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(saveCalls()).toHaveLength(1));
    const email = sentBody().email;
    expect(email.savedDocumentId).toBe(EML_ID);
    expect(email.selectedAttachments).toEqual([{ fileName: NAME, contentSha256: sha256Of(BYTES['att-2']!) }]);
    expect(email.selectedAttachmentFileNames).toEqual([NAME]);
    // The first picture was not ticked, and Other.pdf's name is unique: neither is read.
    expect(reader.getAttachmentContent.mock.calls.map(c => c[0])).toEqual(['att-2']);
    // Both rows show "Adding…" until the add's job finishes (the name alone cannot say which is which).
    await waitFor(() => expect(stateOfRows()).toEqual(['adding', 'adding']));
  });
});

describe('SaveFlow — first save with two same-name attachments (task 145, D3/D5)', () => {
  it('ticking only the second sends only its id; a partly-saved name keeps both tickable with the note', async () => {
    render(<OutlookPane standaloneNames={[NAME]} standaloneCounts={{ [NAME]: 1 }} />);

    expect(stateOfRows()).toEqual(['unsaved', 'unsaved']);
    expect(notes()).toEqual([NOTE]);

    tickRow(1);
    fireEvent.click(screen.getByRole('button', { name: 'Pick matter' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(saveCalls()).toHaveLength(1));
    const email = sentBody().email;
    expect(email.selectedAttachments).toEqual([{ attachmentId: 'att-2', fileName: NAME }]);
    expect(email.selectedAttachmentFileNames).toEqual([NAME]);
    expect(email.attachments.map((a: { attachmentId: string }) => a.attachmentId)).toEqual(['att-1', 'att-2', 'att-3']);
  });

  it('negative: standalone names without counts mark every attachment of that name saved (the name marks)', () => {
    render(<OutlookPane standaloneNames={[NAME]} />);

    expect(stateOfRows()).toEqual(['saved', 'saved']);
    expect(notes()).toEqual([]);
  });
});
