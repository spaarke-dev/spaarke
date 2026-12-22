/**
 * Task 164: an identity kept through a FAILED re-check (`lastReadFailed`) is what the pane last knew, not the server's
 * current answer. After an add, it must not settle the attachments ("not added" from a stale list), and after Refresh it
 * must not overwrite what the saved bar already shows.
 *
 * Real SaveFlow + real useSaveFlow; only fetch, SSE, the Profile section (its Refresh button) and the picker are doubled.
 */
import { useState } from 'react';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { SaveFlow } from '../SaveFlow';
import { EmailContentCaptureContext, type CaptureEmailContent } from '../../hooks/emailContentCaptureContext';
import type { EmailContentCapture } from '../../services/emailContentCapture';
import type { DocumentIdentityState, ResolvedRelatedRecord } from '../../services/documentIdentityService';
import type { AttachmentInfo } from '@shared/adapters/types';

jest.mock('../DocumentProfileSection', () => ({
  DocumentProfileSection: ({ onRefresh }: { onRefresh?: () => void }) => (
    <button type="button" onClick={onRefresh}>
      Refresh profile
    </button>
  ),
}));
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
const A = 'Exhibit A.pdf';
const B = 'Exhibit B.pdf';
const C = 'Exhibit C.pdf';

const pdf = (name: string): AttachmentInfo => ({
  id: `att-${name}`,
  name,
  contentType: 'application/pdf',
  size: 20_000,
  isInline: false,
});

const FILED_RECORD: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: MATTER_ID,
  name: 'MAT-000777',
  displayName: 'Gamma Merger',
  number: 'MAT-000777',
};

const savedEmail = (savedAttachmentNames: string[]): DocumentIdentityState => ({
  kind: 'resolved',
  documentId: EML_ID,
  documentName: 'RE: Discovery schedule',
  fileName: 'RE_ Discovery schedule_a1b2.eml',
  relatedRecord: FILED_RECORD,
  savedAttachmentNames,
});

const response = (status: number, body: unknown) => ({
  ok: status < 400,
  status,
  json: async () => body,
  text: async () => JSON.stringify(body),
});

const capture = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>(async () => ({
  body: '<p>Please see attached.</p>',
  isBodyHtml: true,
  attachments: [],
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
          internetMessageId="<CAF0-141-adding@mail.example.com>"
          itemName="RE: Discovery schedule"
          senderEmail="opposing@counsel.example"
          sentDate={new Date(2026, 10, 20)}
          attachments={[pdf(A), pdf(B), pdf(C)]}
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
const stateOf = (name: string) =>
  (screen.getByText(name).closest('[data-saved-state]') as HTMLElement | null)?.getAttribute('data-saved-state');
const warning = () => screen.queryByTestId('saved-bar-unsaved-attachments');
const addButton = () => screen.queryByRole('button', { name: 'Save' });
const tick = (name: string) => fireEvent.click(screen.getByText(name));

/** The add answers that it queued B and C; the job then reads `AttachmentsQueued` until `finished` is set. */
let finished = false;
// Fake timers: the add watch polls on a timer (3 s in the pane), and waitFor advances fake time itself, so these tests do not
// depend on how fast the machine runs (a loaded CI runner used to starve the real-time waits).
beforeEach(() => {
  jest.useFakeTimers();
  jest.clearAllMocks();
  sessionStorage.clear();
  mockFetch.mockReset();
  finished = false;
  mockFetch.mockImplementation(async (url: string) =>
    String(url).includes('/api/office/save')
      ? response(202, {
          jobId: 'job-141',
          statusUrl: '/api/office/jobs/job-141',
          streamUrl: '/api/office/jobs/job-141/stream',
          status: 'Queued',
          duplicate: false,
          attachmentsAdded: [B, C],
        })
      : String(url).includes('/api/office/jobs/')
        ? response(200, {
            jobId: 'job-141',
            status: 'Completed',
            currentPhase: finished ? 'AttachmentsIncomplete' : 'AttachmentsQueued',
            completedPhases: [],
            result: { artifact: { type: 'Document', id: EML_ID } },
          })
        : response(200, { data: {} })
  );
});

afterEach(() => {
  jest.useRealTimers();
});

async function addBAndC() {
  tick(B);
  tick(C);
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => expect(stateOf(B)).toBe('adding'));
}

const keptFromBefore = (names: string[], displayName = 'Gamma Merger'): DocumentIdentityState => ({
  ...(savedEmail(names) as Extract<DocumentIdentityState, { kind: 'resolved' }>),
  relatedRecord: { ...FILED_RECORD, displayName },
  lastReadFailed: true,
});

describe('SaveFlow — a kept identity is not a fresh read (task 164)', () => {
  it('after an add, a failed re-read leaves the names unknown: never "not added", no Save for them', async () => {
    render(<OutlookPane initial={savedEmail([A])} />);
    await addBAndC();
    identitySettles(savedEmail([A])); // the re-read right after the save

    finished = true;
    await waitFor(() => expect(retry).toHaveBeenCalledTimes(2), { timeout: 8000 });
    identitySettles(keptFromBefore([A]));

    await waitFor(() => expect(screen.queryByText('Adding…')).toBeNull());
    expect(warning()).toBeNull();
    expect(addButton()).toBeNull();
    expect(screen.queryByRole('checkbox', { name: `Select ${B}` })).toBeNull();
  });

  it('a failed Refresh changes nothing in the saved bar', async () => {
    render(<OutlookPane initial={savedEmail([A])} />);
    await addBAndC();
    identitySettles(savedEmail([A]));

    fireEvent.click(screen.getByRole('button', { name: 'Refresh profile' }));
    identitySettles(keptFromBefore([A], 'Old Matter'));

    expect(screen.getByText('Gamma Merger')).toBeInTheDocument();
    expect(screen.queryByText('Old Matter')).toBeNull();
  });
});
