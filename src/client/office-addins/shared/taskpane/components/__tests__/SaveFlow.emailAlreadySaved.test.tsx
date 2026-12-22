/**
 * Task 120 (spaarkeai-word-add-in-r1, owner UAT round 12 O6): an Outlook email that is ALREADY saved to Spaarke opens
 * the Save tab with the same green "Saved to Spaarke" box a save ends on (task 111's machinery) — and an email has NO
 * version mode.
 *
 * - filed → the box and the "Filed to" card name the record; View Document / Copy Link; NO Save, NO Cancel, NO
 *   attachment picker, NO "Related to" picker — nothing to send;
 * - known unfiled → "Not filed to a record yet." + the record picker and "File to record";
 * - task 164 (owner 2026-12-22): a saved email cannot be saved a second time from the pane — no control leads to a
 *   second create, including from the "Document Already Saved" screen (re-filing is done with Change);
 * - while the lookup runs, the line names the item as an email.
 *
 * Real SaveFlow + real useSaveFlow; only fetch, SSE, the Profile section and the picker (a stub) are doubled. No
 * document bytes are supplied — exactly what an Outlook pane has (`canGetDocumentContent` false).
 */
import { useState } from 'react';
import { act, render, screen, fireEvent, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { SaveFlow } from '../SaveFlow';
import { apiClient } from '@shared/services';
import {
  applyFiledRecord,
  resolveEmailIdentity,
  type DocumentIdentityState,
  type ResolvedRelatedRecord,
} from '../../services/documentIdentityService';
import type { AttachmentInfo } from '@shared/adapters/types';

jest.mock('../DocumentProfileSection', () => ({ DocumentProfileSection: () => null }));
jest.mock('../RelatedToPicker', () => {
  const ReactModule = jest.requireActual('react');
  return {
    RelatedToPicker: (props: { onChange: (e: unknown) => void; disabled?: boolean }) =>
      ReactModule.createElement(
        'div',
        { 'data-testid': 'related-to-picker' },
        ReactModule.createElement(
          'button',
          {
            type: 'button',
            disabled: props.disabled,
            onClick: () =>
              props.onChange({
                id: 'AAAAAAAA-0000-0000-0000-00000000000A',
                entityType: 'Matter',
                logicalName: 'sprk_matter',
                name: 'Acme v. Beta',
                displayInfo: 'MAT-000123',
              }),
          },
          'Pick matter'
        )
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
const ORG_URL = 'https://contoso.crm.dynamics.com';
const originalOrgUrl = process.env.ORG_URL;

const ATTACHMENTS: AttachmentInfo[] = [
  { id: 'att-1', name: 'Exhibit A.pdf', contentType: 'application/pdf', size: 2048, isInline: false },
];

const FILED_RECORD: ResolvedRelatedRecord = {
  entityType: 'sprk_matter',
  id: '22222222-2222-2222-2222-222222222222',
  name: 'MAT-000777',
  displayName: 'Gamma Merger',
  number: 'MAT-000777',
};

const savedEmail = (relatedRecord: ResolvedRelatedRecord | null): DocumentIdentityState => ({
  kind: 'resolved',
  documentId: EML_ID,
  documentName: 'RE: Discovery schedule',
  fileName: 'RE_ Discovery schedule_a1b2.eml',
  relatedRecord,
});

type FakeResponse = { ok: boolean; status: number; json: () => Promise<unknown> };
const fake = (ok: boolean, status: number, body: unknown = {}): FakeResponse => ({
  ok,
  status,
  json: async () => body,
});

function OutlookPane({ initial }: { initial: DocumentIdentityState }) {
  const [identity, setIdentity] = useState<DocumentIdentityState | undefined>(initial);
  return (
    <FluentProvider theme={webLightTheme}>
      <SaveFlow
        hostType="outlook"
        itemId="AAMkADAxZWI4YzM4LWVjNTgtNDcwOC1iY2EzLTI1MTc1MGU1MmFhMQBGAAAAAAD/abc+def="
        itemName="RE: Discovery schedule"
        senderEmail="opposing@counsel.example"
        attachments={ATTACHMENTS}
        getAccessToken={jest.fn().mockResolvedValue('token')}
        apiBaseUrl="https://bff"
        canOpenRecord
        {...(identity !== undefined ? { documentIdentity: identity } : {})}
        onRetryDocumentIdentity={jest.fn()}
        onDocumentFiled={(documentId, record) => setIdentity(prev => applyFiledRecord(prev, documentId, record))}
      />
    </FluentProvider>
  );
}

const callsTo = (fragment: string, method?: string) =>
  mockFetch.mock.calls.filter(
    ([url, init]) =>
      String(url).includes(fragment) && (method === undefined || (init as RequestInit | undefined)?.method === method)
  );

beforeEach(() => {
  jest.clearAllMocks();
  mockFetch.mockReset();
  mockFetch.mockResolvedValue(fake(true, 200, { data: {} }));
  process.env.ORG_URL = ORG_URL;
});

afterAll(() => {
  if (originalOrgUrl === undefined) delete process.env.ORG_URL;
  else process.env.ORG_URL = originalOrgUrl;
});

describe('SaveFlow — an Outlook email already in Spaarke (task 120)', () => {
  it('filed: the box names the record; View Document + Copy Link; nothing to send, no version mode', () => {
    render(<OutlookPane initial={savedEmail(FILED_RECORD)} />);

    expect(screen.getByText('Saved to Spaarke')).toBeInTheDocument();
    // Task 141: one section — the record named once, with its number; no separate "Filed to" card.
    expect(screen.getByText('Gamma Merger')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'View Document' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Copy Link' })).toBeInTheDocument();
    // Nothing to send: no Save, no Cancel, no attachment choice, no "Related to" picker.
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Cancel' })).toBeNull();
    // Task 141: the attachments are listed. This identity says nothing about which are saved (no savedAttachmentNames), so
    // none is marked or offered — no checkbox, no "Saved" mark, no "Unsaved attachments" warning.
    expect(screen.getByText('Exhibit A.pdf')).toBeInTheDocument();
    expect(screen.queryByRole('checkbox')).toBeNull();
    expect(screen.queryByRole('img', { name: 'Saved' })).toBeNull();
    expect(screen.queryByText('Unsaved attachments')).toBeNull();
    expect(screen.queryByTestId('related-to-picker')).toBeNull();
    // Never a version of an email.
    expect(screen.queryByText(/new version/i)).toBeNull();
    expect(screen.queryByRole('button', { name: 'Keep as version' })).toBeNull();
    // Task 164: nothing offers to save it a second time.
    expect(screen.queryByRole('button', { name: /save again|new document/i })).toBeNull();
  });

  it('known unfiled: "Not filed to a record yet." + the picker; File to record sends ONE lookup for the .eml', async () => {
    render(<OutlookPane initial={savedEmail(null)} />);

    expect(screen.getByText('Not filed to a record yet.')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Pick matter' }));
    fireEvent.click(screen.getByRole('button', { name: 'File to record' }));

    await waitFor(() => expect(callsTo('/api/v1/documents/', 'PUT')).toHaveLength(1));
    const [url, init] = callsTo('/api/v1/documents/', 'PUT')[0]!;
    expect(url).toBe(`https://bff/api/v1/documents/${EML_ID}`);
    expect(JSON.parse(String((init as RequestInit).body))).toEqual({
      matterLookup: 'aaaaaaaa-0000-0000-0000-00000000000a',
    });
    await waitFor(() => expect(screen.queryByText('Not filed to a record yet.')).toBeNull());
  });

  it('filed through its communication to a record the caller may not see (relatedRecordWithheld): record UNKNOWN — no "Not filed", no picker, no File to record', async () => {
    // The identity is what the pane really builds from the server's answer (review F1), not a hand-made literal.
    const post = jest.spyOn(apiClient, 'post').mockResolvedValue({
      resolved: true,
      documentId: EML_ID,
      documentName: 'RE: Discovery schedule',
      fileName: 'RE_ Discovery schedule_a1b2.eml',
      relatedRecord: null,
      relatedRecordWithheld: true,
      reason: null,
    });
    const identity = await resolveEmailIdentity({ internetMessageId: '<CAF0@mail.example.com>', exchangeItemId: null });
    post.mockRestore();
    expect(identity).not.toBeNull();

    render(<OutlookPane initial={identity!} />);

    expect(screen.getByText('Saved to Spaarke')).toBeInTheDocument();
    expect(screen.getAllByText('Filing record not available here.').length).toBeGreaterThanOrEqual(1);
    expect(screen.queryByText('Not filed to a record yet.')).toBeNull();
    expect(screen.queryByTestId('related-to-picker')).toBeNull();
    expect(screen.queryByRole('button', { name: 'File to record' })).toBeNull();
    expect(callsTo('/api/v1/documents/', 'PUT')).toHaveLength(0);
  });

  // Task 164: behaviour, not a label. Every control of every saved-email state is pressed, each on a fresh pane, and then
  // a record is picked and Save pressed wherever the pane offers them. No press may end in a create request.
  it.each<[string, DocumentIdentityState]>([
    ['filed', savedEmail(FILED_RECORD)],
    ['known unfiled', savedEmail(null)],
    ['filing unknown', { ...(savedEmail(null) as object), relatedRecordKnown: false } as DocumentIdentityState],
  ])('%s: no control in the pane leads to a second create of the .eml', async (_state, identity) => {
    const controls = () => [...screen.queryAllByRole('button'), ...screen.queryAllByRole('checkbox')];
    const first = render(<OutlookPane initial={identity} />);
    const total = controls().length;
    first.unmount();
    expect(total).toBeGreaterThan(0);

    for (let index = 0; index < total; index += 1) {
      const pane = render(<OutlookPane initial={identity} />);
      fireEvent.click(controls()[index]!);
      const pick = screen.queryByRole('button', { name: 'Pick matter' });
      if (pick) fireEvent.click(pick);
      const save = screen.queryByRole('button', { name: 'Save' });
      if (save) fireEvent.click(save);
      await act(() => new Promise<void>(resolve => setTimeout(resolve, 20)));
      pane.unmount();
    }

    expect(callsTo('/api/office/save', 'POST')).toHaveLength(0);
  });

  it('while the lookup runs, the line names the item as an email', () => {
    render(<OutlookPane initial={'checking'} />);

    expect(screen.getByText('Checking whether this email is already in Spaarke…')).toBeInTheDocument();
  });
});

// Task 164: the "Document Already Saved" screen used to offer "Select Different Entity" — for an email, a second create.
describe('SaveFlow — an email save answered "already saved" (task 164)', () => {
  const COMMUNICATION_ID = '9a000000-0000-4000-8000-000000000001';

  /** A pane that did not know the email was saved; the lookup it re-runs on request now finds it. */
  function NotKnownSavedPane({ lookUp }: { lookUp: jest.Mock }) {
    const [identity, setIdentity] = useState<DocumentIdentityState | undefined>(undefined);
    return (
      <FluentProvider theme={webLightTheme}>
        <SaveFlow
          hostType="outlook"
          itemId="AAMkADAxZWI4YzM4LWVjNTgtNDcwOC1iY2EzLTI1MTc1MGU1MmFhMQBGAAAAAAD/abc+def="
          itemName="RE: Discovery schedule"
          senderEmail="opposing@counsel.example"
          getAccessToken={jest.fn().mockResolvedValue('token')}
          apiBaseUrl="https://bff"
          canOpenRecord
          {...(identity !== undefined ? { documentIdentity: identity } : {})}
          onRetryDocumentIdentity={() => {
            lookUp();
            setIdentity({
              ...(savedEmail(FILED_RECORD) as object),
              communicationId: COMMUNICATION_ID,
              communicationRecord: FILED_RECORD,
            } as DocumentIdentityState);
          }}
        />
      </FluentProvider>
    );
  }

  const ALREADY_SAVED = { duplicate: true, documentId: EML_ID, message: 'Already saved.' };

  const saveAnsweredAlreadySaved = async (lookUp: jest.Mock) => {
    mockFetch.mockImplementation(async (url: string) =>
      String(url).includes('/api/office/save')
        ? { ...fake(true, 200), text: async () => JSON.stringify(ALREADY_SAVED) }
        : fake(true, 200, { data: {} })
    );
    render(<NotKnownSavedPane lookUp={lookUp} />);
    fireEvent.click(screen.getByRole('button', { name: 'Pick matter' }));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await screen.findByText('Document Already Saved');
  };

  it('no "Select Different Entity": the way on is the saved email, with View Existing Document and Change', async () => {
    const lookUp = jest.fn();
    await saveAnsweredAlreadySaved(lookUp);

    expect(screen.queryByRole('button', { name: 'Select Different Entity' })).toBeNull();
    expect(screen.getByRole('button', { name: 'View Existing Document' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Show saved email' }));

    expect(await screen.findByText('Saved to Spaarke')).toBeInTheDocument();
    expect(lookUp).toHaveBeenCalledTimes(1);
    expect(screen.getByRole('button', { name: 'Change' })).toBeEnabled();
    expect(screen.queryByTestId('related-to-picker')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
    expect(callsTo('/api/office/save', 'POST')).toHaveLength(1);
  });
});
