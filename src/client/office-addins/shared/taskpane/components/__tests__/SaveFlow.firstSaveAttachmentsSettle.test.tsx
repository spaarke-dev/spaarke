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
  retryIsNoOp = false,
}: {
  attachments: AttachmentInfo[];
  initial: DocumentIdentityState | undefined;
  /** Review fix 2a: a host whose identity retry does nothing (no document URL, no email identity route). */
  retryIsNoOp?: boolean;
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
            if (!retryIsNoOp) setIdentity('checking');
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

describe('SaveFlow — task 151 review fixes', () => {
  it('fix 1: an attachment a later add sent that was not created is "not added", never "not selected"', async () => {
    let saves = 0;
    mockFetch.mockImplementation(async (url: string) => {
      if (String(url).includes('/api/office/save')) {
        saves += 1;
        return saves === 1
          ? accepted()
          : response(202, {
              jobId: 'job-151-add',
              statusUrl: '/api/office/jobs/job-151-add',
              streamUrl: '/api/office/jobs/job-151-add/stream',
              status: 'Queued',
              duplicate: false,
              attachmentsAdded: [B],
            });
      }
      return String(url).includes('/api/office/jobs/')
        ? response(200, {
            jobId: saves === 1 ? 'job-151' : 'job-151-add',
            status: 'Completed',
            currentPhase: 'AttachmentsIncomplete',
            completedPhases: [],
            result: { artifact: { type: 'Document', id: EML_ID } },
          })
        : response(200, { data: {} });
    });
    render(<OutlookPane attachments={[pdf(A), pdf(B)]} initial={undefined} />);

    await firstSaveOfTheEmail([A]);
    identitySettles(savedEmail([A]));
    expect(warningText()).toContain(`Not selected when the email was saved: ${B}.`);

    // The user ticks B and saves to add it; the add's job finishes without creating B.
    fireEvent.click(screen.getByRole('checkbox', { name: `Select ${B}` }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(retry).toHaveBeenCalledTimes(2));
    identitySettles(savedEmail([A]));
    await waitFor(() => expect(retry).toHaveBeenCalledTimes(3), { timeout: 10_000 });
    identitySettles(savedEmail([A]));

    await waitFor(() => expect(stateOf(B)).toBe('unsaved'));
    expect(warningText()).toContain(`Not added after the email was saved: ${B}.`);
    expect(warningText()).not.toContain('Not selected');
  }, 20_000);

  it('fix 2a: a retry that never settles cannot keep "Adding…" forever; the bound still ends the wait, never saved', async () => {
    // Fake timers from the start: the read asked for right after the save is never settled, so its backstop is armed then.
    jest.useFakeTimers();
    render(<OutlookPane attachments={[pdf(A)]} initial={undefined} retryIsNoOp />);

    fireEvent.click(screen.getByRole('button', { name: 'Pick matter' }));
    fireEvent.click(screen.getByRole('checkbox', { name: `Select ${A}` }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(screen.getByText('Saved to Spaarke')).toBeInTheDocument());
    expect(stateOf(A)).toBe('adding');
    expect(retry).toHaveBeenCalledTimes(1);

    for (let step = 0; step < SAVED_ATTACHMENTS_MAX_REREADS * 3; step++) nextRereadComesDue();

    expect(stateOf(A)).not.toBe('adding');
    expect(stateOf(A)).not.toBe('saved');
    expect(screen.queryAllByRole('img', { name: 'Saved' })).toHaveLength(0);
    expect(retry).toHaveBeenCalledTimes(SAVED_ATTACHMENTS_MAX_REREADS);
  });

  it('fix 2b: a re-read asked for while the identity was already checking does not stall the wait', async () => {
    render(<OutlookPane attachments={[pdf(A)]} initial={undefined} />);

    await firstSaveOfTheEmail([A]);
    identitySettles(savedEmail([]));
    expect(stateOf(A)).toBe('adding');

    // Another lookup is in progress when the next re-read comes due: the pane's 'checking' is not a new transition.
    identitySettles('checking');
    nextRereadComesDue();
    expect(retry).toHaveBeenCalledTimes(2);
    identitySettles(savedEmail([]));
    expect(stateOf(A)).toBe('adding');

    // The stalled read is given up after about two intervals and counted; the next one goes out and settles.
    nextRereadComesDue();
    nextRereadComesDue();
    nextRereadComesDue();
    expect(retry).toHaveBeenCalledTimes(3);
    identitySettles(savedEmail([A]));
    expect(stateOf(A)).toBe('saved');
  });
});

describe('SaveFlow — task 151 review: an add\'s finished names never stall in "Adding…"', () => {
  let addJobFinished = false;
  /** An add of B on an email already saved with A: the add queues B; its job finishes when the test says so. */
  const mockAddOfB = () => {
    addJobFinished = false;
    mockFetch.mockImplementation(async (url: string) =>
      String(url).includes('/api/office/save')
        ? response(202, {
            jobId: 'job-151-add',
            statusUrl: '/api/office/jobs/job-151-add',
            streamUrl: '/api/office/jobs/job-151-add/stream',
            status: 'Queued',
            duplicate: false,
            attachmentsAdded: [B],
          })
        : String(url).includes('/api/office/jobs/')
          ? response(200, {
              jobId: 'job-151-add',
              status: 'Completed',
              currentPhase: addJobFinished ? 'AttachmentsAdded' : 'AttachmentsQueued',
              completedPhases: [],
              result: { artifact: { type: 'Document', id: EML_ID } },
            })
          : response(200, { data: {} })
    );
  };
  async function addB() {
    fireEvent.click(screen.getByRole('checkbox', { name: `Select ${B}` }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(stateOf(B)).toBe('adding'));
  }

  it('the job finishes while the identity is already checking: a re-read goes out after the backstop and B settles', async () => {
    jest.useFakeTimers();
    mockAddOfB();
    render(<OutlookPane attachments={[pdf(A), pdf(B)]} initial={savedEmail([A])} />);

    await addB();
    await waitFor(() => expect(retry).toHaveBeenCalledTimes(1));
    identitySettles(savedEmail([A])); // the re-read right after the add: B not created yet

    // The user's own lookup is in progress when the job finishes: the pane's 'checking' is not a new transition.
    identitySettles('checking');
    addJobFinished = true;
    await waitFor(() => expect(retry).toHaveBeenCalledTimes(2), { timeout: 10_000 });
    identitySettles(savedEmail([A, B]));
    expect(stateOf(B)).toBe('adding');

    // Given up after the backstop and asked for again; this one settles.
    nextRereadComesDue();
    nextRereadComesDue();
    nextRereadComesDue();
    expect(retry).toHaveBeenCalledTimes(3);
    identitySettles(savedEmail([A, B]));
    expect(stateOf(B)).toBe('saved');
    expect(screen.queryByText('Adding…')).toBeNull();
  }, 20_000);

  it('with a retry that does nothing, the finished names end unknown after the bound: no mark, no add, no warning', async () => {
    jest.useFakeTimers();
    mockAddOfB();
    addJobFinished = true;
    render(<OutlookPane attachments={[pdf(A), pdf(B)]} initial={savedEmail([A])} retryIsNoOp />);

    await addB();

    // Async steps, so the add's job watch (fetch promises) can run between them and report the job finished.
    for (let step = 0; step < SAVED_ATTACHMENTS_MAX_REREADS * 4; step++) {
      await act(async () => {
        jest.advanceTimersByTime(SAVED_ATTACHMENTS_REREAD_INTERVAL_MS);
      });
    }

    expect(screen.queryByText('Adding…')).toBeNull();
    expect(stateOf(B)).not.toBe('saved');
    expect(stateOf(B)).not.toBe('unsaved');
    expect(warning()).toBeNull();
    expect(screen.queryByRole('checkbox', { name: `Select ${B}` })).toBeNull();
    // Bounded: no endless no-op loop.
    const calls = retry.mock.calls.length;
    expect(calls).toBeLessThanOrEqual(SAVED_ATTACHMENTS_MAX_REREADS + 2);
    for (let step = 0; step < 10; step++) nextRereadComesDue();
    expect(retry).toHaveBeenCalledTimes(calls);
  }, 20_000);
});
