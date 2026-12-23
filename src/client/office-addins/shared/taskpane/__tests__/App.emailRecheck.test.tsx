/**
 * Task 164: a RE-check of a saved email that fails (503, network — returning to the pane, or the re-read after Change or
 * Clear) is not "not saved". The pane keeps what it last knew about THAT email; only a real "not saved" answer clears it,
 * and nothing is carried over to another email. The first lookup on opening the pane is unchanged.
 *
 * Real App, real lookup service and real SaveFlow; only the BFF client, the shell and SaveView (a pass-through to
 * SaveFlow) are doubled.
 */
import { render, screen, waitFor, act } from '@testing-library/react';
import type { ReactNode } from 'react';
import { App } from '../App';
import type { IHostAdapter } from '@shared/adapters';
import { apiClient } from '@shared/services';
import * as SaveViewModule from '../components/views/SaveView';

jest.mock('@shared/services', () => ({
  authService: {
    isAuthenticated: () => true,
    getAccessToken: jest.fn(async () => 'token'),
    getAccount: () => ({ name: 'Guest User', username: 'guest@example.com' }),
    signIn: jest.fn(),
    signOut: jest.fn(),
    clearCache: jest.fn(),
  },
  apiClient: { get: jest.fn(), post: jest.fn() },
  ApiClientError: class ApiClientError extends Error {},
}));
jest.mock('../hooks/useTheme', () => ({
  useTheme: () => ({
    theme: jest.requireActual('@fluentui/react-components').webLightTheme,
    preference: 'system',
    setPreference: jest.fn(),
  }),
}));
jest.mock('../hooks', () => ({
  ...jest.requireActual('../hooks'),
  useLinkedTodosForCommunication: () => ({ count: 0, isLoading: false, error: null }),
}));
jest.mock('../components/TaskPaneShell', () => ({
  TaskPaneShell: ({ children }: { children: ReactNode }) => {
    const { FluentProvider, webLightTheme } = jest.requireActual('@fluentui/react-components');
    return <FluentProvider theme={webLightTheme}>{children}</FluentProvider>;
  },
}));
jest.mock('../components/DocumentProfileSection', () => ({ DocumentProfileSection: () => null }));
jest.mock('../components/RelatedToPicker', () => ({ RelatedToPicker: () => null }));
jest.mock('../components/views/SaveView', () => ({
  SaveView: jest.fn((props: Record<string, unknown>) => {
    const { SaveFlow } = jest.requireActual('../components/SaveFlow');
    return <SaveFlow {...props} hostType="outlook" itemId="item-1" itemName="RE: Discovery schedule" canOpenRecord />;
  }),
}));

const SaveView = SaveViewModule.SaveView as unknown as jest.Mock;
const post = apiClient.post as jest.Mock;
const get = apiClient.get as jest.Mock;

global.fetch = jest.fn(async () => ({ ok: true, status: 200, json: async () => ({ data: {} }) })) as jest.Mock;

const EML_ID = '6fb8c3fa-13c3-f111-a05c-0022482913fc';
const FIRST_EMAIL = '<CAF0-first@mail.example.com>';
const SECOND_EMAIL = '<CAF0-second@mail.example.com>';

const record = (name: string) => ({
  entityType: 'sprk_matter',
  id: '22222222-2222-2222-2222-222222222222',
  name: 'MAT-000777',
  displayName: name,
  number: 'MAT-000777',
});
const SAVED = {
  resolved: true,
  documentId: EML_ID,
  documentName: 'RE: Discovery schedule',
  fileName: 'RE_ Discovery schedule_a1b2.eml',
  relatedRecord: record('Gamma Merger'),
  reason: null,
};
const NOT_SAVED = { resolved: false, documentId: null, reason: 'not_saved' };
const FAILURES: Array<[string, Error]> = [
  ['a 503', Object.assign(new Error('Unavailable'), { error: { status: 503 } })],
  ['a network error', new Error('Failed to fetch')],
];
const NETWORK = FAILURES[1]![1];

let openEmail = FIRST_EMAIL;
const adapter = {
  isInitialized: () => true,
  initialize: jest.fn(),
  getItemId: async () => 'item-1',
  getSubject: async () => 'RE: Discovery schedule',
  getItemType: () => 'email',
  getHostType: () => 'outlook',
  getCapabilities: () => ({
    canGetAttachments: true,
    canGetSender: true,
    canGetDocumentContent: false,
    canGetDocumentUrl: false,
    canResolveEmailIdentity: true,
    canReadDocumentStamp: false,
    canOpenBrowserWindow: false,
    canShowLinkedTodos: false,
    canComposeEmail: false,
    canEmailFromPane: false,
  }),
  getEmailIdentityKeys: async () => ({ internetMessageId: openEmail, exchangeItemId: null }),
} as unknown as IHostAdapter;

const props = () => SaveView.mock.calls[SaveView.mock.calls.length - 1]![0];
const savedBox = () => screen.queryByText('Saved to Spaarke');
const saveButton = () => screen.queryByRole('button', { name: 'Save' });

/** The pane's re-check: what returning to the pane, and the re-read after Change or Clear, call. */
async function recheck() {
  const lookups = post.mock.calls.length;
  await act(async () => {
    props().onRetryDocumentIdentity();
  });
  await waitFor(() => expect(post).toHaveBeenCalledTimes(lookups + 1));
  await waitFor(() => expect(props().documentIdentity).not.toBe('checking'));
}

async function openPane() {
  render(<App hostAdapter={adapter} />);
  await waitFor(() => expect(post).toHaveBeenCalled());
  await waitFor(() => expect(props().documentIdentity).not.toBe('checking'));
}

let warn: jest.SpyInstance;
beforeEach(() => {
  jest.clearAllMocks();
  post.mockReset();
  get.mockReset();
  openEmail = FIRST_EMAIL;
  warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
});
afterEach(() => warn.mockRestore());

describe('App — a failed re-check of a saved email (task 164)', () => {
  it.each(FAILURES)('after %s the saved box stays, with no Save', async (_label, failure) => {
    post.mockResolvedValueOnce(SAVED).mockRejectedValueOnce(failure).mockRejectedValueOnce(failure);
    await openPane();
    expect(savedBox()).toBeInTheDocument();

    await recheck();
    await recheck();

    expect(savedBox()).toBeInTheDocument();
    expect(screen.getByText('Gamma Merger')).toBeInTheDocument();
    expect(saveButton()).toBeNull();
    expect(props().documentIdentity).toMatchObject({ kind: 'resolved', documentId: EML_ID, lastReadFailed: true });
    expect(props().resolvedDocumentId).toBe(EML_ID);
  });

  it('a real "not saved" answer clears it, and a later failure does not bring it back', async () => {
    post.mockResolvedValueOnce(SAVED).mockResolvedValueOnce(NOT_SAVED).mockRejectedValueOnce(NETWORK);
    await openPane();

    await recheck();
    expect(savedBox()).toBeNull();
    expect(saveButton()).toBeInTheDocument();

    await recheck();
    expect(savedBox()).toBeNull();
    expect(props().documentIdentity).toBeUndefined();
  });

  // Outlook's item change also remounts the whole pane (index.itemChanged); this pins the lookup's own rule.
  it('never carries it to another email: a failed lookup of the next one shows nothing of the first', async () => {
    post.mockResolvedValueOnce(SAVED).mockRejectedValueOnce(NETWORK);
    await openPane();

    openEmail = SECOND_EMAIL;
    await recheck();

    expect(savedBox()).toBeNull();
    expect(screen.queryByText('Gamma Merger')).toBeNull();
    expect(props().documentIdentity).toBeUndefined();
  });

  it('keeps the record set by "File to record", not the one from before it', async () => {
    post.mockResolvedValueOnce({ ...SAVED, relatedRecord: null }).mockRejectedValueOnce(NETWORK);
    await openPane();
    await act(async () => {
      props().onDocumentFiled(EML_ID, record('Delta Lease'));
    });

    await recheck();

    expect(screen.getByText('Delta Lease')).toBeInTheDocument();
    expect(screen.queryByText('Not filed to a record yet.')).toBeNull();
  });

  it('keeps the email this pane has just saved (read by its id)', async () => {
    post.mockResolvedValueOnce(NOT_SAVED).mockRejectedValueOnce(NETWORK);
    get.mockResolvedValue(SAVED);
    await openPane();
    await act(async () => {
      props().onComplete(EML_ID, '');
    });
    await waitFor(() => expect(props().documentIdentity).toMatchObject({ kind: 'resolved' }));

    await recheck();

    expect(props().documentIdentity).toMatchObject({ kind: 'resolved', documentId: EML_ID });
    expect(savedBox()).toBeInTheDocument();
  });

  it('the FIRST lookup failing still shows the save form', async () => {
    post.mockRejectedValueOnce(NETWORK);
    await openPane();

    expect(props().documentIdentity).toBeUndefined();
    expect(savedBox()).toBeNull();
    expect(saveButton()).toBeInTheDocument();
  });
});
