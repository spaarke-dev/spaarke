/**
 * CommunicationsWorkspaceWidget — the attachment open-error bar (messaging-communication-app-r4 task 011, fix round 1).
 *
 * "Open in web" with open-links the BFF will not give (403/404/network) used to do nothing; it now shows a message in
 * the bar above the shell. The bar must not stay stuck: the next open clears it, and it can be dismissed.
 *
 * Same harness as `CommunicationsWorkspaceWidget.attachments.test.tsx` (real ConversationWorkspace/View, faked I/O),
 * but `RichFilePreviewDialog` is a stub with an "Open in web" button, so the failure is driven without the 3-dot menu.
 */

import * as React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { throwingAuthenticatedFetch } from '../../../../Spaarke.UI.Components/src/__tests__/helpers/authenticatedFetchDouble';

const BFF = 'https://bff.openerror.test';
const MESSAGE_TYPE = 100000004;
const BODY_PLAINTEXT = 100000000;

// jsdom has no ResizeObserver; MessageBar needs one to mount.
if (typeof globalThis.ResizeObserver === 'undefined') {
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  (globalThis as any).ResizeObserver = class {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
}

function jsonResponse(body: unknown, status = 200): Response {
  return {
    ok: status >= 200 && status < 300,
    status,
    headers: { get: () => 'application/json' },
    json: async () => body,
    text: async () => JSON.stringify(body),
  } as unknown as Response;
}

const MESSAGES = [
  {
    messageId: 'm1',
    body: 'see attached',
    bodyFormat: BODY_PLAINTEXT,
    communicationType: MESSAGE_TYPE,
    from: null,
    subject: null,
    to: [],
    direction: null,
    sentBy: '22222222-2222-2222-2222-222222222222',
    sentByName: 'Colleague',
    sentAt: '2026-07-20T10:00:00Z',
    createdOn: '2026-07-20T10:00:00Z',
    inReplyTo: null,
    privilege: 100000000,
    isInternalOnly: false,
    isPrivate: false,
    attachments: [
      { communicationAttachmentId: 'a1', documentId: 'doc-1', fileName: 'contract.pdf', attachmentType: 100000000 },
    ],
  },
];

// `/open-links` always fails (404) -> AttachmentApiService.getOpenLinks returns null.
const mockAuthenticatedFetch = throwingAuthenticatedFetch(async (url: string) => {
  if (/\/api\/communications\/threads(\?|$)/.test(url)) {
    return jsonResponse({
      threads: [{ threadId: 't1', name: 'Acme', threadType: 100000000, createdOn: '2026-07-19T12:00:00Z' }],
      count: 1,
      nextPageToken: null,
      hasMore: false,
    });
  }
  if (url.includes('/unread-count')) return jsonResponse({ threadId: 't1', since: null, unreadCount: 0 });
  if (/\/api\/communications\/threads\/t1\/messages/.test(url)) {
    return jsonResponse({ threadId: 't1', name: 'Acme', messages: MESSAGES, count: MESSAGES.length });
  }
  return jsonResponse({ title: 'Not Found', status: 404 }, 404);
});

jest.mock('@spaarke/auth', () => ({
  __esModule: true,
  authenticatedFetch: (...args: [string, RequestInit?]) => mockAuthenticatedFetch(...args),
  getAuthProvider: () => ({ getConfig: () => ({ bffBaseUrl: 'https://bff.openerror.test' }) }),
}));

jest.mock('@spaarke/ui-components', () => {
  const actual = jest.requireActual('@spaarke/ui-components');
  return {
    ...actual,
    RichFilePreviewDialog: (props: { open: boolean; onOpenFile: (mode: 'web' | 'desktop') => void }) =>
      props.open ? (
        <div data-testid="preview-stub">
          <button data-testid="preview-open-web" onClick={() => props.onOpenFile('web')}>
            open-web
          </button>
        </div>
      ) : null,
  };
});

import { __resetPublicFeatureFlagsForTests } from '@spaarke/ui-components';
import { CommunicationsWorkspaceWidget } from './CommunicationsWorkspaceWidget';

function renderWidget() {
  (global as unknown as { fetch: jest.Mock }).fetch = jest.fn(async () => ({
    ok: true,
    status: 200,
    json: async () => ({ bffUrl: BFF, msalClientId: 'c', tenantId: 't', featureFlags: {} }),
  }));
  return render(
    <FluentProvider theme={webLightTheme}>
      <CommunicationsWorkspaceWidget />
    </FluentProvider>
  );
}

async function failToOpenInWeb() {
  // Wait for each step the user sees in turn, not only the last: the thread row (the conversation header repeats the
  // name, hence findAll), then the open conversation's composer, then the message. On a cold first render the load is
  // four serial commits (list, selection, conversation mount, messages); one wait across all four ran past the
  // default on a slow CI runner (#1906).
  await screen.findAllByText('Acme');
  await screen.findByLabelText('Message');
  await screen.findByText('see attached');
  fireEvent.click(await screen.findByRole('button', { name: 'Open attachment contract.pdf' }));
  fireEvent.click(await screen.findByTestId('preview-open-web'));
  return screen.findByTestId('attachment-open-error');
}

beforeEach(() => {
  __resetPublicFeatureFlagsForTests();
  mockAuthenticatedFetch.mockClear();
  jest.spyOn(console, 'warn').mockImplementation(() => {});
});

describe('CommunicationsWorkspaceWidget — attachment open-error bar', () => {
  it('"Open in web" with unresolvable open links shows a message instead of doing nothing', async () => {
    renderWidget();
    expect(await failToOpenInWeb()).toHaveTextContent('Could not open the file.');
  });

  it('the next open of an attachment clears the previous error', async () => {
    renderWidget();
    await failToOpenInWeb();

    fireEvent.click(await screen.findByRole('button', { name: 'Open attachment contract.pdf' }));

    await waitFor(() => expect(screen.queryByTestId('attachment-open-error')).toBeNull());
    expect(await screen.findByTestId('preview-stub')).toBeInTheDocument();
  });

  it('the Dismiss action clears the error', async () => {
    renderWidget();
    await failToOpenInWeb();

    fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));

    await waitFor(() => expect(screen.queryByTestId('attachment-open-error')).toBeNull());
  });
});
