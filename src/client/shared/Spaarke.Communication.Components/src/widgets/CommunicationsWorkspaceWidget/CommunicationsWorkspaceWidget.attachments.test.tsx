/**
 * CommunicationsWorkspaceWidget — message attachments (messaging-communication-app-r4 task 011; spec FR-10, FR-11).
 *
 * The widget mounts the REAL shared `<ConversationWorkspace>` + `<ConversationView>`; only I/O is faked:
 *   - `@spaarke/auth`: `authenticatedFetch` (threads, messages, document preview) and `getAuthProvider` (the host BFF URL);
 *   - global `fetch`: the BFF's anonymous `GET {host}/api/config`, which carries the `messageAttachments` flag.
 *
 * Covered:
 *   - FR-11 hide gate: flag true -> the Attach button and both options show; flag false / absent / config fetch failed ->
 *     no attach control at all (never passed, so no way to attach to a BFF that would drop the files);
 *   - FR-10: "Open" on a chip that has a documentId opens RichFilePreviewDialog for that document through the existing
 *     /api/documents/{id}/preview-url route, and does so whatever the flag says (received attachments always open);
 *   - NEGATIVE: a chip without a documentId has no Open button.
 */

import * as React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { throwingAuthenticatedFetch } from '../../../../Spaarke.UI.Components/src/__tests__/helpers/authenticatedFetchDouble';

const BFF = 'https://bff.attachments.test';
const MESSAGE_TYPE = 100000004; // sprk_communicationtype: Message
const BODY_PLAINTEXT = 100000000;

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
      { communicationAttachmentId: 'a2', documentId: null, fileName: 'unresolved.bin', attachmentType: 100000000 },
    ],
  },
];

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
  if (/\/api\/documents\/doc-1\/preview-url/.test(url)) {
    return jsonResponse({ previewUrl: 'https://preview.test/doc-1', documentInfo: null, correlationId: 'c' });
  }
  return jsonResponse({ title: 'Not Found', status: 404 }, 404);
});

jest.mock('@spaarke/auth', () => ({
  __esModule: true,
  authenticatedFetch: (...args: [string, RequestInit?]) => mockAuthenticatedFetch(...args),
  getAuthProvider: () => ({ getConfig: () => ({ bffBaseUrl: 'https://bff.attachments.test' }) }),
}));

import { __resetPublicFeatureFlagsForTests } from '@spaarke/ui-components';
import { CommunicationsWorkspaceWidget } from './CommunicationsWorkspaceWidget';

let configFetch: jest.Mock;

/** Answer the BFF's anonymous `GET /api/config` with these flags, a status, or a network failure. */
function setConfig(result: { featureFlags?: unknown; status?: number } | 'network-error'): void {
  configFetch = jest.fn(async () => {
    if (result === 'network-error') throw new TypeError('Failed to fetch');
    const status = result.status ?? 200;
    return {
      ok: status >= 200 && status < 300,
      status,
      json: async () => ({ bffUrl: BFF, msalClientId: 'c', tenantId: 't', featureFlags: result.featureFlags }),
    } as unknown as Response;
  });
  (global as unknown as { fetch: jest.Mock }).fetch = configFetch;
}

function renderWidget() {
  return render(
    <FluentProvider theme={webLightTheme}>
      <CommunicationsWorkspaceWidget />
    </FluentProvider>
  );
}

/** The conversation is mounted once its message (and so its chips) are on screen. */
async function waitForConversation() {
  // Wait for each step the user sees in turn, not only the last: the thread row (the conversation header repeats the
  // name, hence findAll), then the open conversation's composer, then the message. On a cold first render the load is
  // four serial commits (list, selection, conversation mount, messages); one wait across all four ran past the
  // default on a slow CI runner (#1906).
  await screen.findAllByText('Acme');
  await screen.findByLabelText('Message');
  await screen.findByText('see attached');
}

beforeEach(() => {
  __resetPublicFeatureFlagsForTests();
  mockAuthenticatedFetch.mockClear();
});

describe('CommunicationsWorkspaceWidget — the attach hide gate (FR-11)', () => {
  it('flag on: the Attach button shows, with both "From this computer" and "Spaarke document"', async () => {
    setConfig({ featureFlags: { messageAttachments: true } });
    renderWidget();
    await waitForConversation();

    const attach = await screen.findByRole('button', { name: 'Attach' });
    fireEvent.click(attach);
    expect(await screen.findByRole('menuitem', { name: 'From this computer' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Spaarke document' })).toBeInTheDocument();
    expect(configFetch).toHaveBeenCalledTimes(1);
    expect(configFetch.mock.calls[0][0]).toBe(`${BFF}/api/config`);
  });

  it.each([
    ['the flag is false', { featureFlags: { messageAttachments: false } }],
    ['the flag is absent', { featureFlags: {} }],
    ['the flag is not a boolean', { featureFlags: { messageAttachments: 'true' } }],
    ['the config answers 500', { status: 500, featureFlags: { messageAttachments: true } }],
    ['the config request fails', 'network-error' as const],
  ])('flag off (%s): no attach control and no file input', async (_label, config) => {
    setConfig(config);
    renderWidget();
    await waitForConversation();
    // Let the config read settle before asserting the absence of the control.
    await waitFor(() => expect(configFetch).toHaveBeenCalled());
    await new Promise(resolve => setTimeout(resolve, 0));

    expect(screen.queryByRole('button', { name: 'Attach' })).toBeNull();
    expect(screen.queryByLabelText('Choose files from your computer')).toBeNull();
  });
});

describe('CommunicationsWorkspaceWidget — open a received attachment (FR-10)', () => {
  it('opens RichFilePreviewDialog for the chip that has a documentId, through the preview-url route', async () => {
    setConfig({ featureFlags: {} });
    renderWidget();
    await waitForConversation();

    fireEvent.click(await screen.findByRole('button', { name: 'Open attachment contract.pdf' }));

    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(screen.getByText('contract.pdf', { selector: '[role="dialog"] *' })).toBeInTheDocument();
    await waitFor(() =>
      expect(mockAuthenticatedFetch.mock.calls.some(([u]) => u === `${BFF}/api/documents/doc-1/preview-url`)).toBe(true)
    );
  });

  it('opens it with the attach gate on as well', async () => {
    setConfig({ featureFlags: { messageAttachments: true } });
    renderWidget();
    await waitForConversation();
    fireEvent.click(await screen.findByRole('button', { name: 'Open attachment contract.pdf' }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
  });

  it('NEGATIVE: a chip without a documentId has no Open button (it stays a passive chip)', async () => {
    setConfig({ featureFlags: {} });
    renderWidget();
    await waitForConversation();

    expect(screen.getByText('unresolved.bin')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Open attachment unresolved\.bin/ })).toBeNull();
    // Only the documented chip is openable.
    expect(screen.getAllByRole('button', { name: /^Open attachment / })).toHaveLength(1);
  });
});
