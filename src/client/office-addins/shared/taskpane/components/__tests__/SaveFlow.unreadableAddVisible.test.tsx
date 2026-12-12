/**
 * Task 145 review (P1): the user must SEE which attachment was not saved once the save is over.
 *
 * - An ADD to a saved email where one ticked same-name attachment cannot be read by Outlook: the add goes ahead with the
 *   others, completes into the saved state, and that state shows a visible warning naming the file. (Before the fix the
 *   warning was rendered only by the pre-save form, so after completion only the screen-reader title existed.)
 * - An attachments-only save with one attachment Outlook cannot read: after it ends, the visible banner names the file,
 *   once.
 * - A save that skipped nothing shows no such banner.
 *
 * Every assertion is on the VISIBLE element (the `.sr-only` live region is filtered out).
 * Real SaveFlow + real useSaveFlow; only fetch, SSE, the Profile section and the picker are doubled.
 */
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { SaveFlow } from '../SaveFlow';
import { EmailContentCaptureContext, type CaptureEmailContent } from '../../hooks/emailContentCaptureContext';
import { EmailCaptureError, type EmailContentCapture } from '../../services/emailContentCapture';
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
const NAME = 'Exhibit.pdf';
const pdf = (id: string, name = NAME): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/pdf',
  size: 20_000,
  isInline: false,
});

const FILED_RECORD: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: '22222222-2222-2222-2222-222222222222',
  name: 'MAT-000777',
  displayName: 'Gamma Merger',
  number: 'MAT-000777',
};
const savedEmail: DocumentIdentityState = {
  kind: 'resolved',
  documentId: EML_ID,
  documentName: 'RE: Discovery schedule',
  fileName: 'RE_ Discovery schedule_a1b2.eml',
  relatedRecord: FILED_RECORD,
  savedAttachmentNames: [NAME],
  savedAttachmentCounts: { [NAME]: 1 },
};

const response = (status: number, body: unknown) => ({
  ok: status < 400,
  status,
  json: async () => body,
  text: async () => JSON.stringify(body),
});

const okCapture = (atts: readonly AttachmentInfo[]): EmailContentCapture => ({
  body: '<p>See attached.</p>',
  isBodyHtml: true,
  attachments: atts.map(a => ({
    attachmentId: a.id,
    fileName: a.name,
    size: a.size,
    contentType: a.contentType,
    contentBase64: Buffer.from(`BYTES-${a.id}`).toString('base64'),
    isInline: false,
  })),
  selectedAttachmentFileNames: undefined,
  skipped: [],
});
let unreadableIds: string[] = [];
const capture = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>(async atts => {
  if (atts.some(a => unreadableIds.includes(a.id))) {
    throw new EmailCaptureError('unreadable', { kind: 'attachment-unreadable', fileName: atts[0]?.name ?? '' });
  }
  return okCapture(atts);
});

function OutlookPane({ attachments, identity }: { attachments: AttachmentInfo[]; identity?: DocumentIdentityState }) {
  return (
    <FluentProvider theme={webLightTheme}>
      <EmailContentCaptureContext.Provider value={capture}>
        <SaveFlow
          hostType="outlook"
          itemId="AAMkADAxZWI4YzM4LWVjNTgtNDcwOC1iY2EzLTI1MTc1MGU1MmFhMQBGAAAAAAD/abc+def="
          internetMessageId="<CAF0-145-visible@mail.example.com>"
          itemName="RE: Discovery schedule"
          senderEmail="opposing@counsel.example"
          sentDate={new Date(2026, 10, 20)}
          attachments={attachments}
          getAccessToken={jest.fn().mockResolvedValue('token')}
          apiBaseUrl="https://bff"
          canOpenRecord
          {...(identity !== undefined ? { documentIdentity: identity } : {})}
          onRetryDocumentIdentity={jest.fn()}
        />
      </EmailContentCaptureContext.Provider>
    </FluentProvider>
  );
}

const stateOfRows = () =>
  screen
    .getAllByText(NAME)
    .map(el => (el.closest('[data-saved-state]') as HTMLElement).getAttribute('data-saved-state'));

/** The VISIBLE elements whose own text matches (the sr-only live region is left out). */
const visible = (text: RegExp | string) =>
  screen.queryAllByText(text).filter(el => !el.closest('.sr-only') && !el.closest('[aria-live]'));

beforeEach(() => {
  jest.clearAllMocks();
  sessionStorage.clear();
  mockFetch.mockReset();
  unreadableIds = [];
  mockFetch.mockImplementation(async (url: string) =>
    String(url).includes('/api/office/save')
      ? response(202, {
          jobId: 'job-145',
          statusUrl: '/api/office/jobs/job-145',
          streamUrl: '/api/office/jobs/job-145/stream',
          status: 'Queued',
          duplicate: false,
          attachmentsAdded: [NAME],
        })
      : String(url).includes('/api/office/jobs/')
        ? response(200, {
            jobId: 'job-145',
            status: 'Completed',
            currentPhase: 'AttachmentsQueued',
            completedPhases: [],
            result: { artifact: { type: 'Document', id: EML_ID } },
          })
        : response(200, { data: {} })
  );
});

describe('SaveFlow - a skipped attachment is visible after the save is over (task 145 review P1)', () => {
  it('an add that skipped one unreadable same-name attachment names it in a visible warning after it completes', async () => {
    unreadableIds = ['att-2'];
    render(<OutlookPane attachments={[pdf('att-1'), pdf('att-2')]} identity={savedEmail} />);

    fireEvent.click(screen.getAllByText(NAME)[0]!);
    fireEvent.click(screen.getAllByText(NAME)[1]!);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    // The add completed into the saved state (the saved bar is up) ...
    await waitFor(() => expect(stateOfRows()).toEqual(['adding', 'adding']));
    // ... and the visible warning names the file Outlook could not read, once.
    const banner = await screen.findByTestId('attachments-only-outcome');
    expect(banner.closest('.sr-only')).toBeNull();
    expect(banner).toHaveTextContent('One attachment was not saved:');
    expect(banner).toHaveTextContent(`Outlook could not read "${NAME}"`);
    expect(visible(/Outlook could not read/)).toHaveLength(1);
  });

  it('an attachments-only save that skipped one attachment names it in the visible banner, once', async () => {
    unreadableIds = ['att-bad'];
    const attachments = [pdf('att-bad', 'Bad.pdf'), pdf('att-good', 'Good.pdf')];
    render(<OutlookPane attachments={attachments} />);

    fireEvent.click(screen.getByTestId('save-the-email'));
    fireEvent.click(screen.getByText('Bad.pdf'));
    fireEvent.click(screen.getByText('Good.pdf'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    const banner = await screen.findByTestId('attachments-only-outcome');
    expect(banner.closest('.sr-only')).toBeNull();
    expect(banner).toHaveTextContent('1 of 2 attachments saved. These were not saved:');
    expect(banner).toHaveTextContent('Bad.pdf: Outlook could not read');
    expect(visible(/Bad\.pdf: Outlook could not read/)).toHaveLength(1);
  });

  it('negative: an add with nothing skipped shows no skipped-attachment banner', async () => {
    render(<OutlookPane attachments={[pdf('att-1'), pdf('att-2')]} identity={savedEmail} />);

    fireEvent.click(screen.getAllByText(NAME)[0]!);
    fireEvent.click(screen.getAllByText(NAME)[1]!);
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(stateOfRows()).toEqual(['adding', 'adding']));
    expect(screen.queryByTestId('attachments-only-outcome')).toBeNull();
  });
});
