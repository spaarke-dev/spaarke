/**
 * Task 145 (follow-up): an attached Outlook ITEM is stored as `{name}.eml`, so the server's saved names carry the converted
 * name while the pane's attachment is "Meeting".
 *
 * - An item saved as `Meeting.eml` shows saved (before: it never matched, so it showed unsaved forever).
 * - Adding an unsaved item sends the stored name `Meeting.eml` in both `selectedAttachmentFileNames` and
 *   `selectedAttachments` (before: "Meeting", a part the stored `.eml` does not hold).
 * - A FILE attachment named "Meeting" is unaffected: only a saved "Meeting" marks it.
 *
 * Real SaveFlow + real useSaveFlow; only fetch, SSE, the Profile section, the picker and the email reader are doubled.
 */
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { SaveFlow } from '../SaveFlow';
import { EmailContentCaptureContext, type CaptureEmailContent } from '../../hooks/emailContentCaptureContext';
import type { EmailContentCapture } from '../../services/emailContentCapture';
import type { DocumentIdentityState, ResolvedRelatedRecord } from '../../services/documentIdentityService';
import type { AttachmentInfo } from '@shared/adapters/types';

jest.mock('../DocumentProfileSection', () => ({ DocumentProfileSection: () => null }));
jest.mock('../RelatedToPicker', () => ({ RelatedToPicker: () => null }));
jest.mock('../../services/SseClient', () => ({
  createSseConnection: jest.fn(() => ({ close: jest.fn() })),
}));

const mockFetch = jest.fn();
global.fetch = mockFetch;

Object.defineProperty(global.crypto, 'subtle', {
  configurable: true,
  value: { digest: jest.fn(async () => new Uint8Array(32).buffer) },
});

const EML_ID = '6fb8c3fa-13c3-f111-a05c-0022482913fc';
const MATTER_ID = '22222222-2222-2222-2222-222222222222';

const attached = (id: string, name: string, attachmentType: 'item' | 'file'): AttachmentInfo => ({
  id,
  name,
  contentType: attachmentType === 'item' ? 'application/octet-stream' : 'application/pdf',
  size: 20_000,
  isInline: false,
  attachmentType,
});

const FILED_RECORD: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: MATTER_ID,
  name: 'MAT-000777',
  displayName: 'Gamma Merger',
  number: 'MAT-000777',
};

const savedEmail = (names: string[]): DocumentIdentityState => ({
  kind: 'resolved',
  documentId: EML_ID,
  documentName: 'RE: Meetings',
  fileName: 'RE_ Meetings_a1b2.eml',
  relatedRecord: FILED_RECORD,
  savedAttachmentNames: names,
});

const response = (status: number, body: unknown) => ({
  ok: status < 400,
  status,
  json: async () => body,
  text: async () => JSON.stringify(body),
});

const capture = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>(async () => ({
  body: '<p>See attached.</p>',
  isBodyHtml: true,
  attachments: [],
  selectedAttachmentFileNames: undefined,
  skipped: [],
}));

function OutlookPane({ attachments, identity }: { attachments: AttachmentInfo[]; identity: DocumentIdentityState }) {
  return (
    <FluentProvider theme={webLightTheme}>
      <EmailContentCaptureContext.Provider value={capture}>
        <SaveFlow
          hostType="outlook"
          itemId="AAMkADAxZWI4YzM4LWVjNTgtNDcwOC1iY2EzLTI1MTc1MGU1MmFhMQBGAAAAAAD/abc+def="
          internetMessageId="<CAF0-145-item@mail.example.com>"
          itemName="RE: Meetings"
          senderEmail="opposing@counsel.example"
          sentDate={new Date(2026, 10, 20)}
          attachments={attachments}
          getAccessToken={jest.fn().mockResolvedValue('token')}
          apiBaseUrl="https://bff"
          canOpenRecord
          documentIdentity={identity}
          onRetryDocumentIdentity={jest.fn()}
        />
      </EmailContentCaptureContext.Provider>
    </FluentProvider>
  );
}

const saveCalls = () => mockFetch.mock.calls.filter(([url]) => String(url).includes('/api/office/save'));
const sentBody = (index = 0) => JSON.parse(String((saveCalls()[index]![1] as RequestInit).body));
const stateOf = (name: string) =>
  (screen.getByText(name).closest('[data-saved-state]') as HTMLElement | null)?.getAttribute('data-saved-state');

beforeEach(() => {
  jest.clearAllMocks();
  sessionStorage.clear();
  mockFetch.mockReset();
  mockFetch.mockImplementation(async (url: string, init?: RequestInit) =>
    String(url).includes('/api/office/save')
      ? response(202, {
          jobId: 'job-145',
          statusUrl: '/api/office/jobs/job-145',
          streamUrl: '/api/office/jobs/job-145/stream',
          status: 'Queued',
          duplicate: false,
          attachmentsAdded: JSON.parse(String(init?.body)).email.selectedAttachmentFileNames,
        })
      : String(url).includes('/api/office/jobs/')
        ? response(200, { jobId: 'job-145', status: 'Completed', completedPhases: [] })
        : response(200, { data: {} })
  );
});

describe('SaveFlow — attached items are matched by their stored name (task 145)', () => {
  it('an item saved as Meeting.eml shows saved; the file next to it is unsaved', () => {
    render(
      <OutlookPane
        attachments={[attached('i', 'Meeting', 'item'), attached('f', 'Notes.pdf', 'file')]}
        identity={savedEmail(['Meeting.eml'])}
      />
    );

    expect(stateOf('Meeting')).toBe('saved');
    expect(stateOf('Notes.pdf')).toBe('unsaved');
  });

  it('adding an unsaved item sends its stored name, Meeting.eml, in both lists', async () => {
    render(
      <OutlookPane
        attachments={[attached('i', 'Meeting', 'item'), attached('f', 'Notes.pdf', 'file')]}
        identity={savedEmail(['Notes.pdf'])}
      />
    );

    expect(stateOf('Meeting')).toBe('unsaved');
    fireEvent.click(screen.getByText('Meeting'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(saveCalls()).toHaveLength(1));
    const email = sentBody().email;
    expect(email.selectedAttachmentFileNames).toEqual(['Meeting.eml']);
    expect(email.selectedAttachments).toEqual([{ fileName: 'Meeting.eml' }]);
    // The names the server answers with ("Meeting.eml") are matched back to the item: it shows "Adding…".
    await waitFor(() => expect(stateOf('Meeting')).toBe('adding'));
  });

  it('negative: a FILE attachment named "Meeting" is not marked by a saved Meeting.eml, and is added under its own name', async () => {
    render(<OutlookPane attachments={[attached('f', 'Meeting', 'file')]} identity={savedEmail(['Meeting.eml'])} />);

    expect(stateOf('Meeting')).toBe('unsaved');
    fireEvent.click(screen.getByText('Meeting'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(saveCalls()).toHaveLength(1));
    expect(sentBody().email.selectedAttachmentFileNames).toEqual(['Meeting']);
    expect(sentBody().email.selectedAttachments).toEqual([{ fileName: 'Meeting' }]);
  });
});
