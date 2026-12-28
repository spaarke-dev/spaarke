/**
 * CommunicationMessageActionsApp — what it hands the shared compose box (#3930, #4522).
 *
 *   - the attach handlers are passed only when the BFF's `GET /api/config` reports `messageAttachments: true`;
 *   - a message posted into a thread hides To/Cc/Bcc in both placements; a respond without a thread keeps them;
 *   - the send result goes back to the box, and the App's own notice names a file that was not attached.
 *
 * Real: the App, its host-context helpers and the feature-flag reader. Stubbed: the compose box (records its props), the
 * send call, the handler factory, the auth bootstrap and `fetch`.
 */
import * as React from 'react';
import { act, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { __resetPublicFeatureFlagsForTests } from '@spaarke/ui-components/dist/services/publicFeatureFlags';

// eslint-disable-next-line @typescript-eslint/no-explicit-any
let mockBox: Record<string, any> = {};
let mockAuthError: string | null = null;
const mockSend = jest.fn();
const mockUpload = jest.fn();
const mockLookup = jest.fn();

jest.mock('@spaarke/ui-components', () => ({
  TimelineComposeBox: (props: Record<string, unknown>) => {
    mockBox = props;
    return null;
  },
  sendCommunication: (...args: unknown[]) => mockSend(...args),
  cleanGuid: (id?: string | null) => (id ?? '').replace(/[{}]/g, '').toLowerCase(),
  getXrm: () => (globalThis as unknown as { Xrm: unknown }).Xrm,
}));
jest.mock(
  '@spaarke/ui-components/dist/components/EmailComposer',
  () => ({
    createXrmEmailComposeHandlers: () => ({ onUploadLocalAttachment: mockUpload, onLookupRecord: mockLookup }),
  }),
  { virtual: true }
);
jest.mock('@spaarke/communication-components/logic/pcf-host', () => ({
  ...jest.requireActual('@spaarke/communication-components/logic/pcf-host'),
  usePcfAuthBootstrap: () => ({ authReady: true, authError: mockAuthError, bffBaseUrl: 'https://bff.example.test' }),
}));

import { CommunicationMessageActionsApp } from '../CommunicationMessageActionsApp';

const RECORD = '22222222-2222-2222-2222-222222222222';
const THREAD = '33333333-3333-3333-3333-333333333333';
const MESSAGE_TYPE = 100000004;

const fetchMock = jest.fn();

function mockFlag(value: unknown): void {
  fetchMock.mockReset().mockResolvedValue({
    ok: true,
    json: async () => ({ featureFlags: { messageAttachments: value } }),
  });
  (globalThis as unknown as { fetch: unknown }).fetch = fetchMock;
}

async function renderApp(entity: string, record: Record<string, unknown> | Error = {}) {
  const page = (globalThis as unknown as { Xrm: { Page: { data: { entity: { getEntityName: () => string } } } } }).Xrm
    .Page;
  page.data.entity.getEntityName = () => entity;
  const context = {
    parameters: {},
    webAPI: {
      retrieveRecord: jest.fn(async () => {
        if (record instanceof Error) throw record;
        return record;
      }),
    },
  } as unknown as React.ComponentProps<typeof CommunicationMessageActionsApp>['context'];
  const ui = () => (
    <FluentProvider theme={webLightTheme}>
      <CommunicationMessageActionsApp context={context} readOnly={false} version="0.0.0" />
    </FluentProvider>
  );
  const { rerender } = render(ui());
  await waitFor(() => expect(fetchMock).toHaveBeenCalled());
  // Let the config read, the record read and their re-renders land before a negative assertion.
  const settle = () => act(async () => new Promise<void>(resolve => setTimeout(resolve, 0)));
  await settle();
  return {
    updateHost: async () => {
      rerender(ui());
      await settle();
    },
  };
}

beforeEach(() => {
  mockBox = {};
  mockAuthError = null;
  mockSend.mockReset().mockResolvedValue({ communicationId: 'c1' });
  __resetPublicFeatureFlagsForTests();
  mockFlag(true);
});

describe('attach handlers follow the messageAttachments flag', () => {
  it('passes both, and allows a message with files and no text, when the flag is on', async () => {
    await renderApp('sprk_communicationthread');
    expect(mockBox.onUploadLocalAttachment).toBe(mockUpload);
    expect(mockBox.onLookupRecord).toBe(mockLookup);
    expect(mockBox.allowEmptyBodyWithAttachments).toBe(true);
    expect(mockBox.discardUploadsAfterSend).toBe(true);
  });

  it.each([false, undefined, 'true'])('passes neither when the flag is %p', async value => {
    mockFlag(value);
    await renderApp('sprk_communicationthread');
    expect(mockBox.onSend).toBeDefined();
    expect(mockBox.onUploadLocalAttachment).toBeUndefined();
    expect(mockBox.onLookupRecord).toBeUndefined();
  });
});

describe('To/Cc/Bcc are hidden only when the message goes into a thread (#4522)', () => {
  it('hides them on the thread form', async () => {
    await renderApp('sprk_communicationthread');
    expect(mockBox.hideRecipients).toBe(true);
  });

  it('hides them for a respond to a message in a thread', async () => {
    await renderApp('sprk_communication', {
      sprk_communicationtype: MESSAGE_TYPE,
      _sprk_communicationthread_value: THREAD,
    });
    expect(mockBox.hideRecipients).toBe(true);
  });

  it('keeps them for a respond to a message without a thread', async () => {
    await renderApp('sprk_communication', { sprk_communicationtype: MESSAGE_TYPE, sprk_from: 'alice@example.com' });
    expect(mockBox.hideRecipients).toBe(false);
    expect(mockBox.defaultTo).toEqual(['alice@example.com']);
  });
});

describe('a record there is nothing to respond to (#4767)', () => {
  const EMAIL_TYPE = 100000000;

  it.each([null, 'Sign-in failed.'])('shows nothing on an email record (sign-in error: %p)', async authError => {
    mockAuthError = authError;
    await renderApp('sprk_communication', {
      sprk_communicationtype: EMAIL_TYPE,
      _sprk_communicationthread_value: THREAD,
    });
    expect(document.body.textContent).toBe('');
    expect(mockBox.onSend).toBeUndefined();
  });

  it('says so when the record cannot be read, because it may be a Message', async () => {
    const warn = jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    await renderApp('sprk_communication', new Error('read failed'));
    expect(screen.getByText(/type of this communication is not known/)).toBeInTheDocument();
    expect(mockBox.onSend).toBeUndefined();
    warn.mockRestore();
  });

  it('shows nothing on a new record, and the reply box once it is saved as a Message', async () => {
    const entity = (globalThis as unknown as { Xrm: { Page: { data: { entity: { getId: () => string } } } } }).Xrm.Page
      .data.entity;
    const savedId = entity.getId;
    entity.getId = () => '';
    try {
      const { updateHost } = await renderApp('sprk_communication', {
        sprk_communicationtype: MESSAGE_TYPE,
        _sprk_communicationthread_value: THREAD,
      });
      expect(document.body.textContent).toBe('');

      entity.getId = savedId;
      await updateHost();
      expect(mockBox.onSend).toBeDefined();
      expect(mockBox.hideRecipients).toBe(true);
    } finally {
      entity.getId = savedId;
    }
  });

  it('still tells a form designer when the table is not supported', async () => {
    await renderApp('sprk_matter');
    expect(screen.getByText(/place this control on the sprk_communicationthread form/)).toBeInTheDocument();
  });
});

describe('sending', () => {
  it('posts the document ids into the thread, returns the result to the box and names a file not attached', async () => {
    const result = {
      communicationId: 'c1',
      attachmentsNotAttached: [{ documentId: 'doc-1', fileName: 'terms.pdf', reason: 'ATTACHMENT_NOT_STORED' }],
    };
    mockSend.mockResolvedValue(result);
    await renderApp('sprk_communicationthread');

    let returned: unknown;
    await act(async () => {
      returned = await mockBox.onSend({
        to: [],
        subject: 'Terms',
        body: '',
        bodyFormat: 'HTML',
        attachmentDocumentIds: ['doc-1'],
        isInternalOnly: false,
      });
    });

    expect(mockSend.mock.calls[0][0]).toMatchObject({
      to: [],
      body: '',
      communicationType: 'message',
      threadId: RECORD,
      attachmentDocumentIds: ['doc-1'],
    });
    expect(returned).toBe(result);
    expect(mockBox.hostShowsNotAttached).toBe(true);
    expect(screen.getByText('Sent, but not attached: terms.pdf.')).toBeInTheDocument();
  });
});
