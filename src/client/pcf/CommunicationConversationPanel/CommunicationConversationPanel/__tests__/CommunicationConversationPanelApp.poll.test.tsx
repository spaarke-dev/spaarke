/**
 * Wiring of the panel's by-regarding read to the shared `useRegardingPoll` (bff-performance-r1 task 035, FR-04 / NFR-03).
 *
 * The hook itself (back-off, pause when hidden, resume) is covered by the shared library's poll tests; here the hook is
 * replaced by a recorder, so the tests pin only what the panel owns:
 *  - the record and `enabled` it passes (no read before auth is ready or without a resolved record);
 *  - `paused` while its own conversation modal is open (the hook's dialog-frame signal cannot see an in-page modal);
 *  - a raw read (`onResult`) renders the preview, and a read error shows the same notice as before;
 *  - the panel makes no other by-regarding read.
 */
import * as React from 'react';
import { act, render, screen, fireEvent } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

const MOCK_MATTER = { entityType: 'sprk_matter', id: '33333333-3333-4333-8333-333333333333' };

// Mutable per-test host state read by the mocked pcf-host module.
const mockHost = {
  authReady: true,
  authError: null as string | null,
  context: MOCK_MATTER as { entityType: string; id: string } | null,
};
const mockPollCalls: Array<Record<string, any>> = []; // eslint-disable-line @typescript-eslint/no-explicit-any
const mockReadByRegarding = jest.fn();

jest.mock('@spaarke/ui-components', () => ({
  ...jest.requireActual('./uiComponentsShim'),
  useRegardingPoll: (options: Record<string, unknown>) => {
    mockPollCalls.push(options);
    return { pollNow: jest.fn(), notifyUserAction: jest.fn() };
  },
  readByRegarding: (...args: unknown[]) => mockReadByRegarding(...args),
  cleanGuid: (value: string) => value,
  getXrm: () => undefined,
}));
jest.mock('@spaarke/auth', () => ({ authenticatedFetch: jest.fn() }), { virtual: true });
jest.mock(
  '@spaarke/communication-components/logic/pcf-host',
  () => ({
    usePcfAuthBootstrap: () => ({
      authReady: mockHost.authReady,
      authError: mockHost.authError,
      bffBaseUrl: 'https://bff.test',
    }),
    createHostContext: () => ({
      getHostRecordId: () => MOCK_MATTER.id,
      getHostEntityName: () => MOCK_MATTER.entityType,
    }),
    resolveRegardingContext: () => mockHost.context,
    readPcfManifestSettings: () => ({ showVersionFooter: false }),
    PcfShellFrame: ({
      notice,
      children,
    }: {
      notice?: { message?: string; label?: string };
      children?: React.ReactNode;
    }) => (
      <div>
        {notice && <div data-testid="notice">{notice.message ?? notice.label}</div>}
        {children}
      </div>
    ),
  }),
  { virtual: true }
);
jest.mock('../../../shared/utils/environmentVariables', () => ({
  getMsalClientId: jest.fn(),
  getBffApiAppId: jest.fn(),
  getApiBaseUrl: jest.fn(),
  getTenantId: jest.fn(),
}));
jest.mock('../ConversationModal', () => ({
  ConversationModal: ({ onClose }: { onClose: () => void }) => (
    <div data-testid="conversation-modal">
      <button onClick={onClose}>close-modal</button>
    </div>
  ),
}));

import { CommunicationConversationPanelApp } from '../CommunicationConversationPanelApp';

function rawRead() {
  return {
    entityType: MOCK_MATTER.entityType,
    recordId: MOCK_MATTER.id,
    threadCount: 4,
    messageCount: 2,
    threads: [
      {
        threadId: 'thread-1',
        name: 'Engagement letter',
        count: 2,
        messages: [
          {
            messageId: 'm1',
            body: 'First body',
            bodyFormat: 0,
            communicationType: 100000000,
            from: 'alice@example.com',
            subject: 'Kick-off',
            to: ['bob@example.com'],
            direction: 100000000,
            sentBy: null,
            sentByName: 'Alice',
            sentAt: '2026-01-01T10:00:00Z',
            createdOn: '2026-01-01T10:00:00Z',
            inReplyTo: null,
            privilege: 100000000,
            isInternalOnly: false,
            isPrivate: false,
            attachments: [],
          },
          {
            messageId: 'm2',
            body: 'Second body',
            bodyFormat: 0,
            communicationType: 100000000,
            from: 'bob@example.com',
            subject: 'Re: Kick-off',
            to: ['alice@example.com'],
            direction: 100000001,
            sentBy: null,
            sentByName: 'Bob',
            sentAt: '2026-01-01T11:00:00Z',
            createdOn: '2026-01-01T11:00:00Z',
            inReplyTo: 'm1',
            privilege: 100000000,
            isInternalOnly: false,
            isPrivate: false,
            attachments: [],
          },
        ],
      },
    ],
  };
}

function renderPanel() {
  const context = {
    parameters: { title: { raw: 'MESSAGES' } },
    webAPI: {},
    userSettings: { userId: '{11111111-1111-4111-8111-111111111111}' },
  } as unknown as React.ComponentProps<typeof CommunicationConversationPanelApp>['context'];
  return render(
    <FluentProvider theme={webLightTheme}>
      <CommunicationConversationPanelApp context={context} version="1.18.14" />
    </FluentProvider>
  );
}

const lastPoll = () => mockPollCalls[mockPollCalls.length - 1];

describe('CommunicationConversationPanelApp polling (task 035)', () => {
  beforeEach(() => {
    mockPollCalls.length = 0;
    mockReadByRegarding.mockReset();
    mockHost.authReady = true;
    mockHost.authError = null;
    mockHost.context = MOCK_MATTER;
  });

  it('polls through useRegardingPoll for the host record, with no direct by-regarding read', () => {
    renderPanel();
    expect(lastPoll()).toMatchObject({
      entityType: MOCK_MATTER.entityType,
      id: MOCK_MATTER.id,
      enabled: true,
      paused: false,
      bffBaseUrl: 'https://bff.test',
    });
    expect(mockReadByRegarding).not.toHaveBeenCalled();
  });

  it('does not poll before auth is ready', () => {
    mockHost.authReady = false;
    renderPanel();
    expect(lastPoll().enabled).toBe(false);
  });

  it('does not poll without a resolved record', () => {
    mockHost.context = null;
    renderPanel();
    expect(lastPoll().enabled).toBe(false);
  });

  it('renders the preview, thread name and counter from the raw read the hook delivers', () => {
    renderPanel();
    expect(screen.getByTestId('notice')).toHaveTextContent('Loading conversations');
    act(() => lastPoll().onResult(rawRead()));
    expect(screen.queryByTestId('notice')).toBeNull();
    expect(screen.getByText('Engagement letter')).toBeInTheDocument();
    // "N of M": one thread shown of the four on the record.
    expect(screen.getByLabelText('Conversations shown counter')).toHaveTextContent('1 of 4');
  });

  it('flags a thread "New" once a later read grows it past the first read', () => {
    renderPanel();
    act(() => lastPoll().onResult(rawRead()));
    expect(screen.queryByText('New')).toBeNull();
    const grown = rawRead();
    grown.threads[0].count = 3;
    act(() => lastPoll().onResult(grown));
    expect(screen.getByText('New')).toBeInTheDocument();
  });

  it('shows the read error notice when the hook reports one before any read', () => {
    renderPanel();
    act(() => lastPoll().onError(new Error('by-regarding failed (500)')));
    expect(screen.getByTestId('notice')).toHaveTextContent('by-regarding failed (500)');
  });

  it('falls back to the generic message for a non-Error failure, and a good read clears the error', () => {
    renderPanel();
    act(() => lastPoll().onError('boom'));
    expect(screen.getByTestId('notice')).toHaveTextContent('Failed to load conversations.');
    act(() => lastPoll().onResult(rawRead()));
    expect(screen.queryByTestId('notice')).toBeNull();
  });

  it('passes paused while its conversation modal is open and clears it after close', () => {
    renderPanel();
    act(() => lastPoll().onResult(rawRead()));
    expect(lastPoll().paused).toBe(false);

    fireEvent.click(screen.getByRole('button', { name: /open conversations in full view/i }));
    expect(screen.getByTestId('conversation-modal')).toBeInTheDocument();
    expect(lastPoll().paused).toBe(true);

    fireEvent.click(screen.getByText('close-modal'));
    expect(screen.queryByTestId('conversation-modal')).toBeNull();
    expect(lastPoll().paused).toBe(false);
  });

  it('keeps polling when the modal is asked for before the first read (notification deep link), then pauses once it shows', () => {
    window.history.pushState({}, '', '/?sprk_openconversation=1');
    try {
      renderPanel();
      // The modal was asked for, but it renders only after a read: the poll must not stop the read it waits for.
      expect(screen.queryByTestId('conversation-modal')).toBeNull();
      expect(lastPoll().paused).toBe(false);

      act(() => lastPoll().onResult(rawRead()));
      expect(screen.getByTestId('conversation-modal')).toBeInTheDocument();
      expect(lastPoll().paused).toBe(true);
    } finally {
      window.history.pushState({}, '', '/');
    }
  });
});
