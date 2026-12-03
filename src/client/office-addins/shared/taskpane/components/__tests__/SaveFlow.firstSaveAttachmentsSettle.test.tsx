/**
 * Task 151 (owner 2026-12-03): right after an email save, the attachments it sent are never reported unsaved while the
 * server is still creating them; and an attachment that really is unsaved is named in the warning with its reason and
 * the next step.
 *
 * The save job reads Completed before the worker creates the attachment documents, so the identity re-read right after
 * the save lists none of them. The pane now shows the sent ones as "Adding…" (the existing `adding` state) and re-reads
 * a bounded number of times; one the server lists is saved, one still missing at the bound is unsaved ("Not added after
 * the email was saved").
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
import {
  SAVED_ATTACHMENTS_MAX_REREADS,
  SAVED_ATTACHMENTS_REREAD_INTERVAL_MS,
} from '../../services/savedEmailAttachments';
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

Object.defineProperty(global.crypto, 'subtle', {
  configurable: true,
  value: { digest: jest.fn(async () => new Uint8Array(32).buffer) },
});

const EML_ID = '6fb8c3fa-13c3-f111-a05c-0022482913fc';
const MATTER_ID = '22222222-2222-2222-2222-222222222222';
const A = 'Exhibit A.pdf';
const B = 'Exhibit B.pdf';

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

const savedEmail = (savedAttachmentNames: string[] | undefined): DocumentIdentityState => ({
  kind: 'resolved',
  documentId: EML_ID,
  documentName: 'RE: Discovery schedule',
  fileName: 'RE_ Discovery schedule_a1b2.eml',
  relatedRecord: FILED_RECORD,
  ...(savedAttachmentNames !== undefined ? { savedAttachmentNames } : {}),
});

const response = (status: number, body: unknown) => ({
  ok: status < 400,
  status,
  json: async () => body,
  text: async () => JSON.stringify(body),
});
const accepted = () =>
  response(202, {
    jobId: 'job-151',
    statusUrl: '/api/office/jobs/job-151',
    streamUrl: '/api/office/jobs/job-151/stream',
    status: 'Queued',
    duplicate: false,
  });
const completedOn = (documentId: string) =>
  response(200, {
    jobId: 'job-151',
    status: 'Completed',
    completedPhases: [],
    result: { artifact: { type: 'Document', id: documentId } },
  });

const capture = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>(
  async (attachments, selected) => ({
    body: '<p>Please see attached.</p>',
    isBodyHtml: true,
    attachments: [],
    selectedAttachmentFileNames: attachments.filter(a => selected.has(a.id)).map(a => a.name),
    selectedAttachments: attachments
      .filter(a => selected.has(a.id))
      .map(a => ({ attachmentId: a.id, fileName: a.name })),
    skipped: [],
  })
);

let setIdentityFromTest: (next: DocumentIdentityState | undefined) => void = () => undefined;
const retry = jest.fn();

function OutlookPane({
  attachments,
  initial,
}: {
  attachments: AttachmentInfo[];
  initial: DocumentIdentityState | undefined;
}) {
  const [identity, setIdentity] = useState<DocumentIdentityState | undefined>(initial);
  setIdentityFromTest = setIdentity;
  return (
    <FluentProvider theme={webLightTheme}>
      <EmailContentCaptureContext.Provider value={capture}>
        <SaveFlow
          hostType="outlook"
          itemId="AAMkADAxZWI4YzM4LWVjNTgtNDcwOC1iY2EzLTI1MTc1MGU1MmFhMQBGAAAAAAD/abc+def="
          internetMessageId="<CAF0-151@mail.example.com>"
          itemName="RE: Discovery schedule"
          senderEmail="opposing@counsel.example"
          sentDate={new Date(2026, 10, 20)}
          attachments={attachments}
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

/** The identity re-read settles with what the server answered. */
const identitySettles = (next: DocumentIdentityState | undefined) => act(() => setIdentityFromTest(next));
/** The pane's next bounded re-read comes due. */
const nextRereadComesDue = () =>
  act(() => {
    jest.advanceTimersByTime(SAVED_ATTACHMENTS_REREAD_INTERVAL_MS);
  });

const stateOf = (name: string) =>
  (screen.getByText(name).closest('[data-saved-state]') as HTMLElement | null)?.getAttribute('data-saved-state');
/** The visible warning (never the sr-only live region). */
const warning = () => screen.queryByTestId('saved-bar-unsaved-attachments');
const warningText = () => warning()?.textContent ?? '';

async function firstSaveOfTheEmail(ticked: string[]) {
  fireEvent.click(screen.getByRole('button', { name: 'Pick matter' }));
  for (const name of ticked) fireEvent.click(screen.getByRole('checkbox', { name: `Select ${name}` }));
  fireEvent.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => expect(screen.getByText('Saved to Spaarke')).toBeInTheDocument());
  // The bounded re-reads run on the pane's timer from here on.
  jest.useFakeTimers();
}

beforeEach(() => {
  jest.clearAllMocks();
  sessionStorage.clear();
  mockFetch.mockReset();
  mockFetch.mockImplementation(async (url: string) =>
    String(url).includes('/api/office/save')
      ? accepted()
      : String(url).includes('/api/office/jobs/')
        ? completedOn(EML_ID)
        : response(200, { data: {} })
  );
});

afterEach(() => {
  jest.useRealTimers();
});

describe('SaveFlow — no false "Unsaved attachments" right after an email save (task 151)', () => {
  it('a sent attachment the first re-read does not list yet shows "Adding…", no warning, then saved', async () => {
    render(<OutlookPane attachments={[pdf(A)]} initial={undefined} />);

    await firstSaveOfTheEmail([A]);
    expect(retry).toHaveBeenCalledTimes(1);

    // The save job read Completed before the worker created the attachment document: the re-read lists none.
    identitySettles(savedEmail([]));
    expect(stateOf(A)).toBe('adding');
    expect(screen.getByText('Adding…')).toBeInTheDocument();
    expect(warning()).toBeNull();
    expect(screen.queryByRole('checkbox', { name: `Select ${A}` })).toBeNull();

    // The next re-read comes due and the server now lists it.
    nextRereadComesDue();
    expect(retry).toHaveBeenCalledTimes(2);
    identitySettles(savedEmail([A]));

    expect(stateOf(A)).toBe('saved');
    expect(warning()).toBeNull();

    // Settled: no further re-reads.
    nextRereadComesDue();
    nextRereadComesDue();
    expect(retry).toHaveBeenCalledTimes(2);
  });

  it('one the server never lists ends unsaved at the bound, and the warning names it, the reason and the next step', async () => {
    render(<OutlookPane attachments={[pdf(A)]} initial={undefined} />);

    await firstSaveOfTheEmail([A]);
    identitySettles(savedEmail([]));

    for (let read = 2; read <= SAVED_ATTACHMENTS_MAX_REREADS; read++) {
      expect(stateOf(A)).toBe('adding');
      expect(warning()).toBeNull();
      nextRereadComesDue();
      expect(retry).toHaveBeenCalledTimes(read);
      identitySettles(savedEmail([]));
    }

    expect(stateOf(A)).toBe('unsaved');
    expect(warning()).toBeInTheDocument();
    expect(warningText()).toContain('Unsaved attachments');
    expect(warningText()).toContain(
      `Not added after the email was saved: ${A}. Tick it below and select Save to add it.`
    );
    expect(warningText()).not.toMatch(/already in spaarke/i);
    expect(screen.getByRole('checkbox', { name: `Select ${A}` })).toBeInTheDocument();

    // The bound is the bound: no more re-reads.
    nextRereadComesDue();
    nextRereadComesDue();
    expect(retry).toHaveBeenCalledTimes(SAVED_ATTACHMENTS_MAX_REREADS);
  });

  it('an attachment left unticked at the save is named with "not selected when the email was saved"', async () => {
    render(<OutlookPane attachments={[pdf(A), pdf(B)]} initial={undefined} />);

    await firstSaveOfTheEmail([A]);
    identitySettles(savedEmail([A]));

    expect(stateOf(A)).toBe('saved');
    expect(stateOf(B)).toBe('unsaved');
    expect(warningText()).toContain(
      `Not selected when the email was saved: ${B}. Tick it below and select Save to add it.`
    );
    expect(warningText()).not.toContain(A);
  });

  it('while a sent attachment is still being added, an unticked one is named but the sent one is not', async () => {
    render(<OutlookPane attachments={[pdf(A), pdf(B)]} initial={undefined} />);

    await firstSaveOfTheEmail([A]);
    identitySettles(savedEmail([]));

    expect(stateOf(A)).toBe('adding');
    expect(stateOf(B)).toBe('unsaved');
    expect(warningText()).toContain(`Not selected when the email was saved: ${B}.`);
    expect(warningText()).not.toContain(A);
  });

  it('a reopened email with an unsaved attachment names it: "not saved with this email"', () => {
    render(<OutlookPane attachments={[pdf(A), pdf(B)]} initial={savedEmail([A])} />);

    expect(stateOf(B)).toBe('unsaved');
    expect(warningText()).toContain('Unsaved attachments');
    expect(warningText()).toContain(`Not saved with this email: ${B}. Tick it below and select Save to add it.`);
    expect(warningText()).not.toMatch(/already in spaarke/i);
  });
});
