/**
 * ConversationModal — message attachment wiring (messaging-communication-app-r4 task 012, FR-10 / FR-11).
 *
 * The PCF modal mounts the shared `<ConversationView/>` through the workspace's `renderConversation` seam. This pins
 * what it passes down:
 *   - `onOpenAttachment` is ALWAYS wired (never gated); opening an attachment that has a `documentId` renders the
 *     deep-imported `RichFilePreviewDialog`; an attachment without one opens nothing;
 *   - `onUploadLocalAttachment` / `onLookupRecord` (from `createXrmEmailComposeHandlers`) are passed ONLY when the
 *     BFF's anonymous `GET /api/config` reports `featureFlags.messageAttachments === true`.
 *
 * Real code under test: `ConversationModal`, the real `usePublicFeatureFlag` reader (mapped to its source by
 * `jest.config.js`), and the real `useConversationAttachmentOpen` + `AttachmentApiService`. Stubbed: the heavy shared
 * conversation widgets, the email handler factory, the preview dialog and the BFF (`fetch`, `@spaarke/auth`).
 */
import * as React from 'react';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type { AuthenticatedFetchFn } from '@spaarke/ui-components';
import { __resetPublicFeatureFlagsForTests } from '@spaarke/ui-components/dist/services/publicFeatureFlags';

// The last props the modal handed to <ConversationView/> (prefixed `mock` so jest's hoisting accepts the reference).
// eslint-disable-next-line @typescript-eslint/no-explicit-any
let mockViewProps: Record<string, any> = {};
const mockUpload = jest.fn();
const mockLookup = jest.fn();
const mockCreateHandlers = jest.fn(() => ({ onUploadLocalAttachment: mockUpload, onLookupRecord: mockLookup }));

// Workspace stub: renders the modal's `renderConversation` output for one thread (as the real shell does).
// ConversationView stub: records its props; shows an "attach control" only when an attach handler arrived (the real
// view's rule) and an Open button per chip that has a document.
jest.mock('@spaarke/ui-components', () => {
  const R = require('react');
  return {
    ConversationWorkspace: (p: { authenticatedFetch: unknown; bffBaseUrl?: string; renderConversation: Function }) =>
      R.createElement(
        'div',
        { 'data-testid': 'workspace-stub' },
        p.renderConversation({
          threadId: 'thread-1',
          authenticatedFetch: p.authenticatedFetch,
          bffBaseUrl: p.bffBaseUrl,
        })
      ),
    ConversationView: (props: Record<string, unknown>) => {
      mockViewProps = props;
      return R.createElement(
        'div',
        { 'data-testid': 'view-stub' },
        (props.onUploadLocalAttachment || props.onLookupRecord) &&
          R.createElement('button', { 'data-testid': 'attach-control' }, 'Attach')
      );
    },
    createXrmNavigationService: () => ({}),
  };
});
jest.mock('@spaarke/ui-components/dist/components/EmailComposer', () => ({
  createXrmEmailComposeHandlers: (...args: unknown[]) => (mockCreateHandlers as (...a: unknown[]) => unknown)(...args),
}));
jest.mock('@spaarke/ui-components/dist/components/FilePreview/RichFilePreviewDialog', () => {
  const R = require('react');
  return {
    RichFilePreviewDialog: (p: {
      documentId: string;
      documentName: string;
      onOpenFile: (mode: 'web' | 'desktop') => void;
      onOpenRecord: () => void;
      onClose: () => void;
    }) =>
      R.createElement(
        'div',
        { 'data-testid': 'preview-dialog', 'data-document-id': p.documentId },
        p.documentName,
        R.createElement(
          'button',
          { 'data-testid': 'dialog-desktop', onClick: () => p.onOpenFile('desktop') },
          'desktop'
        ),
        R.createElement('button', { 'data-testid': 'dialog-record', onClick: () => p.onOpenRecord() }, 'record')
      ),
  };
});
const mockOpenInDesktopApp = jest.fn();
jest.mock('@spaarke/ui-components/dist/utils/openInDesktopApp', () => ({
  openInDesktopApp: (...args: unknown[]) => mockOpenInDesktopApp(...args),
  OPEN_IN_DESKTOP_FAILED_MESSAGE: 'Could not open in desktop.',
}));
// The attachment API service and preview hook call the BFF through the shared auth fetch.
jest.mock('@spaarke/auth', () => ({
  authenticatedFetch: jest.fn().mockResolvedValue({ ok: true, json: async () => ({}) }),
}));

import { ConversationModal } from '../ConversationModal';

const BFF = 'https://bff.example.test';
const authFetch = jest.fn() as unknown as AuthenticatedFetchFn;
const noop = () => {};

const WITH_DOC = { id: 'att-1', documentId: 'doc-1', fileName: 'contract.pdf' };
const NO_DOC = { id: 'att-2', fileName: 'unresolved.txt' };
const MESSAGE = { id: 'msg-1', attachments: [WITH_DOC, NO_DOC] };

function mockConfigFlag(value: unknown): jest.Mock {
  const fetchMock = jest.fn().mockResolvedValue({
    ok: true,
    json: async () => ({ featureFlags: value === undefined ? {} : { messageAttachments: value } }),
  });
  (globalThis as unknown as { fetch: unknown }).fetch = fetchMock;
  return fetchMock;
}

/** Let a pending macrotask (the config `fetch` promise chain and the flag re-render) run before a negative assertion. */
const flushMacrotask = () => act(async () => new Promise<void>(resolve => setTimeout(resolve, 0)));

/** For a negative gate case: wait until the config read was made AND has settled, then flush, before asserting absence. */
async function settleConfigRead(fetchMock: jest.Mock) {
  await waitFor(() => expect(fetchMock).toHaveBeenCalled());
  await flushMacrotask();
}

/** `bffBaseUrl: null` mounts the modal with NO base URL (an omitted argument would take the default). */
async function renderModal(bffBaseUrl: string | null = BFF) {
  const onOpenRecord = jest.fn();
  const utils = render(
    <FluentProvider theme={webLightTheme}>
      <ConversationModal
        open
        onClose={noop}
        entityType="sprk_matter"
        id="44444444-4444-4444-4444-444444444444"
        authenticatedFetch={authFetch}
        bffBaseUrl={bffBaseUrl ?? undefined}
        currentUserSystemUserId="11111111-1111-1111-1111-111111111111"
        threadNames={{}}
        onOpenRecord={onOpenRecord}
      />
    </FluentProvider>
  );
  // Let the (cached) /api/config read settle and the flag re-render land.
  await act(async () => {
    await Promise.resolve();
  });
  return { ...utils, onOpenRecord };
}

beforeEach(() => {
  mockViewProps = {};
  mockUpload.mockClear();
  mockLookup.mockClear();
  mockCreateHandlers.mockClear();
  mockOpenInDesktopApp.mockReset();
  __resetPublicFeatureFlagsForTests();
});

describe('ConversationModal — message attachments (task 012 / FR-10, FR-11)', () => {
  describe('open (FR-10) — never gated', () => {
    it.each([
      ['flag off', false],
      ['flag absent', undefined],
    ])('wires onOpenAttachment with the %s', async (_label, flag) => {
      mockConfigFlag(flag);
      await renderModal();
      expect(typeof mockViewProps.onOpenAttachment).toBe('function');
    });

    it('opens the preview dialog for an attachment that has a documentId', async () => {
      mockConfigFlag(false);
      await renderModal();
      expect(screen.queryByTestId('preview-dialog')).toBeNull();

      act(() => mockViewProps.onOpenAttachment(WITH_DOC, MESSAGE));

      const dialog = await screen.findByTestId('preview-dialog');
      expect(dialog).toHaveAttribute('data-document-id', 'doc-1');
      expect(dialog).toHaveTextContent('contract.pdf');
    });

    it('opens nothing for an attachment without a documentId', async () => {
      mockConfigFlag(true);
      await renderModal();

      act(() => mockViewProps.onOpenAttachment(NO_DOC, MESSAGE));

      expect(screen.queryByTestId('preview-dialog')).toBeNull();
    });
  });

  describe('attach (FR-11) — behind the BFF flag', () => {
    it('passes no attach handlers and renders no attach control while the flag is off', async () => {
      const fetchMock = mockConfigFlag(false);
      await renderModal();
      await settleConfigRead(fetchMock);
      expect(mockViewProps.onUploadLocalAttachment).toBeUndefined();
      expect(mockViewProps.onLookupRecord).toBeUndefined();
      expect(screen.queryByTestId('attach-control')).toBeNull();
    });

    it('passes no attach handlers when the BFF does not report the flag', async () => {
      const fetchMock = mockConfigFlag(undefined);
      await renderModal();
      await settleConfigRead(fetchMock);
      expect(mockViewProps.onUploadLocalAttachment).toBeUndefined();
      expect(mockViewProps.onLookupRecord).toBeUndefined();
    });

    it('passes no attach handlers when the config read fails', async () => {
      const fetchMock = jest.fn().mockRejectedValue(new Error('network'));
      (globalThis as unknown as { fetch: unknown }).fetch = fetchMock;
      await renderModal();
      await settleConfigRead(fetchMock);
      expect(mockViewProps.onUploadLocalAttachment).toBeUndefined();
      expect(mockViewProps.onLookupRecord).toBeUndefined();
    });

    it('passes no attach handlers when the PCF has no BFF base URL (and does not read the config)', async () => {
      const fetchMock = mockConfigFlag(true);
      await renderModal(null);
      await flushMacrotask();
      expect(mockViewProps.onUploadLocalAttachment).toBeUndefined();
      expect(mockViewProps.onLookupRecord).toBeUndefined();
      expect(fetchMock).not.toHaveBeenCalled();
    });

    it('passes the email factory handlers once the flag is on, and shows the attach control', async () => {
      const fetchMock = mockConfigFlag(true);
      await renderModal();
      await waitFor(() => expect(mockViewProps.onUploadLocalAttachment).toBe(mockUpload));
      // The lookup is the factory's, wrapped so the modal yields while it is open (#4423): it delegates unchanged.
      const picked = { id: 'doc-9', name: 'NDA.docx', entityType: 'sprk_document' };
      mockLookup.mockResolvedValueOnce(picked);
      await act(async () => {
        await expect(mockViewProps.onLookupRecord('sprk_document')).resolves.toBe(picked);
      });
      expect(mockLookup).toHaveBeenCalledWith('sprk_document');
      expect(screen.getByTestId('attach-control')).toBeInTheDocument();
      // The handlers come from the shared factory, built with the PCF's fetch and host-only BFF URL.
      expect(mockCreateHandlers).toHaveBeenCalledWith({ authenticatedFetch: authFetch, bffBaseUrl: BFF });
      // Anonymous config read against the host.
      expect(fetchMock).toHaveBeenCalledWith(`${BFF}/api/config`, expect.objectContaining({ method: 'GET' }));
    });

    it('keeps open wired and working when the flag is on', async () => {
      mockConfigFlag(true);
      await renderModal();
      await waitFor(() => expect(mockViewProps.onUploadLocalAttachment).toBe(mockUpload));
      act(() => mockViewProps.onOpenAttachment(WITH_DOC, MESSAGE));
      expect(await screen.findByTestId('preview-dialog')).toHaveAttribute('data-document-id', 'doc-1');
    });
  });

  describe('document lookup side pane (#4423)', () => {
    /** Mounts with the flag on and a lookup that stays open until `close` is called. */
    async function openLookup(onClose: jest.Mock) {
      mockConfigFlag(true);
      let close: (v: unknown) => void = () => {};
      mockLookup.mockImplementationOnce(() => new Promise(resolve => (close = resolve)));
      render(
        <FluentProvider theme={webLightTheme}>
          <ConversationModal
            open
            onClose={onClose}
            entityType="sprk_matter"
            id="44444444-4444-4444-4444-444444444444"
            authenticatedFetch={authFetch}
            bffBaseUrl={BFF}
            currentUserSystemUserId="11111111-1111-1111-1111-111111111111"
            threadNames={{}}
            onOpenRecord={jest.fn()}
          />
        </FluentProvider>
      );
      await waitFor(() => expect(typeof mockViewProps.onLookupRecord).toBe('function'));
      let result: Promise<unknown> = Promise.resolve();
      act(() => {
        result = mockViewProps.onLookupRecord('sprk_document');
      });
      return { close: (v: unknown) => close(v), result };
    }

    it('yields to the pane while the lookup is open and stops yielding when it closes', async () => {
      const onClose = jest.fn();
      const { close, result } = await openLookup(onClose);
      // Yielding: the surface is inert, so a click in the pane outside it is not a light-dismiss of the modal.
      await waitFor(() => expect(screen.getByRole('dialog')).toHaveAttribute('inert'));

      await act(async () => {
        close(null);
        await result;
      });

      await waitFor(() => expect(screen.getByRole('dialog')).not.toHaveAttribute('inert'));
      expect(onClose).not.toHaveBeenCalled();
    });

    it('stops yielding when the lookup fails', async () => {
      mockConfigFlag(true);
      mockLookup.mockRejectedValueOnce(new Error('lookup failed'));
      await renderModal();
      await waitFor(() => expect(typeof mockViewProps.onLookupRecord).toBe('function'));
      await act(async () => {
        await expect(mockViewProps.onLookupRecord('sprk_document')).rejects.toThrow('lookup failed');
      });
      await waitFor(() => expect(screen.getByRole('dialog')).not.toHaveAttribute('inert'));
    });

    it('does not yield before any lookup opens', async () => {
      mockConfigFlag(true);
      await renderModal();
      await waitFor(() => expect(typeof mockViewProps.onLookupRecord).toBe('function'));
      expect(screen.getByRole('dialog')).not.toHaveAttribute('inert');
    });
  });

  describe('preview dialog actions', () => {
    it('shows an error bar and closes the dialog when "Open in desktop" fails', async () => {
      mockConfigFlag(false);
      (mockOpenInDesktopApp as jest.Mock).mockRejectedValueOnce(new Error('boom'));
      jest.spyOn(console, 'error').mockImplementation(() => {});
      await renderModal();
      act(() => mockViewProps.onOpenAttachment(WITH_DOC, MESSAGE));
      expect(screen.queryByTestId('attachment-open-error')).toBeNull();

      fireEvent.click(await screen.findByTestId('dialog-desktop'));

      expect(await screen.findByTestId('attachment-open-error')).toHaveTextContent('Could not open in desktop.');
      expect(screen.queryByTestId('preview-dialog')).toBeNull();
    });

    it('hands "Open record" to the host as the sprk_document record', async () => {
      mockConfigFlag(false);
      const { onOpenRecord } = await renderModal();
      act(() => mockViewProps.onOpenAttachment(WITH_DOC, MESSAGE));
      fireEvent.click(await screen.findByTestId('dialog-record'));
      expect(onOpenRecord).toHaveBeenCalledWith('sprk_document', 'doc-1');
    });
  });
});
