/**
 * Task 145: the life of an add of ONE of two same-name attachments (two `Exhibit.pdf`, one already saved).
 *
 * - While the add's job runs, both show "Adding…" (the name cannot say which copy is being made) — before task 145 the name
 *   was already "saved" and the add was never shown.
 * - When the job finished and the server's count for the name GREW (1 → 2): both are saved, and the title says it was added.
 * - When the job finished and the count did not grow (still 1): the second copy was not made — both stay unsaved and tickable
 *   with the "1 of 2 files named … is already saved" line, and the title says it could not be added. By name alone the name
 *   looked saved and the title claimed success.
 *
 * Real SaveFlow + real useSaveFlow; only fetch, SSE, the Profile section and the picker are doubled.
 */
import { useState } from 'react';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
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
const NAME = 'Exhibit.pdf';

const pdf = (id: string): AttachmentInfo => ({
  id,
  name: NAME,
  contentType: 'application/pdf',
  size: 20_000,
  isInline: false,
});
const ATTACHMENTS = [pdf('att-1'), pdf('att-2')];

const FILED_RECORD: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: MATTER_ID,
  name: 'MAT-000777',
  displayName: 'Gamma Merger',
  number: 'MAT-000777',
};

const savedEmail = (count: number): DocumentIdentityState => ({
  kind: 'resolved',
  documentId: EML_ID,
  documentName: 'RE: Discovery schedule',
  fileName: 'RE_ Discovery schedule_a1b2.eml',
  relatedRecord: FILED_RECORD,
  savedAttachmentNames: [NAME],
  savedAttachmentCounts: { [NAME]: count },
});

const response = (status: number, body: unknown) => ({
  ok: status < 400,
  status,
  json: async () => body,
  text: async () => JSON.stringify(body),
});

const capture = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>(async atts => ({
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
}));

let setIdentityFromTest: (next: DocumentIdentityState | undefined) => void = () => undefined;
const retry = jest.fn();

function OutlookPane({ initial }: { initial: DocumentIdentityState }) {
  const [identity, setIdentity] = useState<DocumentIdentityState | undefined>(initial);
  setIdentityFromTest = setIdentity;
  return (
    <FluentProvider theme={webLightTheme}>
      <EmailContentCaptureContext.Provider value={capture}>
        <SaveFlow
          hostType="outlook"
          itemId="AAMkADAxZWI4YzM4LWVjNTgtNDcwOC1iY2EzLTI1MTc1MGU1MmFhMQBGAAAAAAD/abc+def="
          internetMessageId="<CAF0-145-finished@mail.example.com>"
          itemName="RE: Discovery schedule"
          senderEmail="opposing@counsel.example"
          sentDate={new Date(2026, 10, 20)}
          attachments={ATTACHMENTS}
          getAccessToken={jest.fn().mockResolvedValue('token')}
          apiBaseUrl="https://bff"
          canOpenRecord
          {...(identity !== undefined ? { documentIdentity: identity } : {})}
          onRetryDocumentIdentity={() => {
            retry();
            // The pane's real retry (App.resolveOpenEmailIdentity) shows 'checking' first; the test settles it.
            setIdentity('checking');
          }}
        />
      </EmailContentCaptureContext.Provider>
    </FluentProvider>
  );
}

const identitySettles = (next: DocumentIdentityState) => act(() => setIdentityFromTest(next));
const stateOfRows = () =>
  screen
    .getAllByText(NAME)
    .map(el => (el.closest('[data-saved-state]') as HTMLElement).getAttribute('data-saved-state'));
const titleStartingWith = (text: RegExp) => screen.queryAllByText(text).filter(el => !el.closest('.sr-only'));
const notes = () => screen.queryAllByTestId('attachment-partial-saved-note').map(n => n.textContent);

let phaseWhenFinished: string | null = null;
// Fake timers: the add watch polls on a timer, and waitFor advances fake time itself.
beforeEach(() => {
  jest.useFakeTimers();
  jest.clearAllMocks();
  sessionStorage.clear();
  mockFetch.mockReset();
  phaseWhenFinished = null;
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
            currentPhase: phaseWhenFinished ?? 'AttachmentsQueued',
            completedPhases: [],
            result: { artifact: { type: 'Document', id: EML_ID } },
          })
        : response(200, { data: {} })
  );
});

afterEach(() => {
  jest.useRealTimers();
});

async function addTheSecond() {
  fireEvent.click(screen.getAllByText(NAME)[1]!);
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => expect(stateOfRows()).toEqual(['adding', 'adding']));
  identitySettles(savedEmail(1)); // the re-read right after the save: the worker has not made the copy yet
  expect(retry).toHaveBeenCalledTimes(1);
}

async function jobFinishes(phase: string, count: number) {
  phaseWhenFinished = phase;
  await waitFor(() => expect(retry).toHaveBeenCalledTimes(2), { timeout: 8000 });
  identitySettles(savedEmail(count));
}

describe('SaveFlow — adding the second of two same-name attachments (task 145)', () => {
  it('while the job runs both show "Adding…" and the title says it is being added', async () => {
    render(<OutlookPane initial={savedEmail(1)} />);

    await addTheSecond();

    expect(stateOfRows()).toEqual(['adding', 'adding']);
    expect(titleStartingWith(/^Adding 1 attachment to the saved email/)).toHaveLength(1);
  });

  it('the job finished and the count grew (1 → 2): both saved, and the title says it was added', async () => {
    render(<OutlookPane initial={savedEmail(1)} />);

    await addTheSecond();
    await jobFinishes('AttachmentsAdded', 2);

    await waitFor(() => expect(stateOfRows()).toEqual(['saved', 'saved']));
    expect(titleStartingWith(/^1 attachment added to the saved email$/)).toHaveLength(1);
    expect(notes()).toEqual([]);
  }, 15000);

  it('the job finished and the count did NOT grow (still 1): the second copy was not made — both unsaved, and the title says so', async () => {
    render(<OutlookPane initial={savedEmail(1)} />);

    await addTheSecond();
    await jobFinishes('AttachmentsIncomplete', 1);

    await waitFor(() => expect(stateOfRows()).toEqual(['unsaved', 'unsaved']));
    expect(titleStartingWith(/^1 attachment could not be added to the saved email\.$/)).toHaveLength(1);
    expect(titleStartingWith(/^1 attachment added/)).toHaveLength(0);
    expect(notes()).toEqual(['1 of 2 files named Exhibit.pdf is already saved']);
    expect(screen.getByTestId('saved-bar-unsaved-attachments')).toBeInTheDocument();
  }, 15000);
});
