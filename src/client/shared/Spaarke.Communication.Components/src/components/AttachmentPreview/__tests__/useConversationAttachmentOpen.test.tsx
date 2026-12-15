/**
 * useConversationAttachmentOpen (messaging-communication-app-r4 FR-10) — the shared adapter that turns
 * ConversationView's `onOpenAttachment(attachment, message)` into the `useAttachmentPreview` dialog props.
 */
import { act, renderHook } from '@testing-library/react';
import {
  useConversationAttachmentOpen,
  toAttachmentItem,
  type IConversationAttachment,
  type IConversationAttachmentMessage,
  type IUseConversationAttachmentOpenOptions,
} from '../useConversationAttachmentOpen';

jest.mock('@spaarke/auth', () => ({ authenticatedFetch: jest.fn() }));

const a = (id: string, documentId: string | undefined, fileName: string): IConversationAttachment => ({
  id,
  documentId,
  fileName,
});

const A1 = a('att-1', 'doc-1', 'one.pdf');
const A2 = a('att-2', undefined, 'no-document.txt');
const A3 = a('att-3', 'doc-3', 'three.docx');
const MESSAGE: IConversationAttachmentMessage = { attachments: [A1, A2, A3] };

function setup() {
  const apiService = {
    getPreviewUrl: jest.fn().mockResolvedValue('https://preview'),
    getOpenLinks: jest.fn().mockResolvedValue({ webUrl: 'https://sp/web' }),
  };
  const opts: IUseConversationAttachmentOpenOptions = {
    apiService: apiService as unknown as IUseConversationAttachmentOpenOptions['apiService'],
    apiBaseUrl: 'https://bff',
    openInDesktopApp: jest.fn().mockResolvedValue(undefined),
    openInDesktopFailedMessage: 'desktop failed',
    logTag: 'Test',
    onOpenRecord: jest.fn(),
    openExternal: jest.fn(),
  };
  const hook = renderHook(() => useConversationAttachmentOpen(opts));
  return { hook, opts, apiService };
}

describe('useConversationAttachmentOpen', () => {
  it('has no dialog until an attachment is opened', () => {
    const { hook } = setup();
    expect(hook.result.current.dialogProps).toBeNull();
  });

  it('opens the clicked attachment, browsing only the message attachments that have a document', () => {
    const { hook } = setup();
    act(() => hook.result.current.onOpenAttachment(A3, MESSAGE));
    expect(hook.result.current.dialogProps).toMatchObject({
      open: true,
      documentId: 'doc-3',
      documentName: 'three.docx',
      navigationTotal: 2,
      currentIndex: 1,
    });
    act(() => hook.result.current.dialogProps?.onNavigate(0));
    expect(hook.result.current.dialogProps).toMatchObject({ documentId: 'doc-1', currentIndex: 0 });
    act(() => hook.result.current.dialogProps?.onClose());
    expect(hook.result.current.dialogProps).toBeNull();
  });

  it('shows the browse list of the message that was clicked, not an earlier one', () => {
    const { hook } = setup();
    const other: IConversationAttachmentMessage = { attachments: [a('att-9', 'doc-9', 'nine.pdf')] };
    act(() => hook.result.current.onOpenAttachment(A1, MESSAGE));
    act(() => hook.result.current.dialogProps?.onClose());
    act(() => hook.result.current.onOpenAttachment(other.attachments[0], other));
    expect(hook.result.current.dialogProps).toMatchObject({ documentId: 'doc-9', navigationTotal: 1, currentIndex: 0 });
  });

  it('opens nothing for an attachment without a documentId', () => {
    const { hook } = setup();
    act(() => hook.result.current.onOpenAttachment(A2, MESSAGE));
    expect(hook.result.current.dialogProps).toBeNull();
  });

  it('keeps the clicked attachment openable even when its message does not list it', () => {
    const { hook } = setup();
    act(() => hook.result.current.onOpenAttachment(A1, { attachments: [] }));
    expect(hook.result.current.dialogProps).toMatchObject({ documentId: 'doc-1', navigationTotal: 1, currentIndex: 0 });
  });

  it('passes the preview fetch and record open through the host inputs (useAttachmentPreview unchanged)', async () => {
    const { hook, opts, apiService } = setup();
    act(() => hook.result.current.onOpenAttachment(A1, MESSAGE));
    await act(async () => {
      await hook.result.current.dialogProps?.fetchPreviewUrl();
    });
    expect(apiService.getPreviewUrl).toHaveBeenCalledWith('doc-1');
    act(() => hook.result.current.dialogProps?.onOpenRecord());
    expect(opts.onOpenRecord).toHaveBeenCalledWith('doc-1');
  });
});

describe('useConversationAttachmentOpen — open failures (owned here, not by each host; #2866)', () => {
  it('has no open error until an open fails', () => {
    const { hook } = setup();
    expect(hook.result.current.openError).toBeNull();
  });

  it('sets the error and closes the preview when "Open in web" finds no web URL', async () => {
    const { hook, apiService } = setup();
    apiService.getOpenLinks.mockResolvedValue(null);
    act(() => hook.result.current.onOpenAttachment(A1, MESSAGE));
    await act(async () => {
      hook.result.current.dialogProps?.onOpenFile('web');
      await Promise.resolve();
    });
    expect(hook.result.current.openError).toBe('Could not open the file.');
    expect(hook.result.current.dialogProps).toBeNull();
  });

  it('sets the host failure message and closes the preview when "Open in desktop" fails', async () => {
    const { hook, opts } = setup();
    (opts.openInDesktopApp as jest.Mock).mockRejectedValue(new Error('boom'));
    const error = jest.spyOn(console, 'error').mockImplementation(() => undefined);
    act(() => hook.result.current.onOpenAttachment(A1, MESSAGE));
    await act(async () => {
      hook.result.current.dialogProps?.onOpenFile('desktop');
      await new Promise(r => setTimeout(r, 0));
    });
    error.mockRestore();
    expect(hook.result.current.openError).toBe('desktop failed');
    expect(hook.result.current.dialogProps).toBeNull();
  });

  it('sets the error and closes the preview when "Copy link" finds no web URL', async () => {
    const { hook, apiService } = setup();
    apiService.getOpenLinks.mockResolvedValue({});
    act(() => hook.result.current.onOpenAttachment(A1, MESSAGE));
    await act(async () => {
      hook.result.current.dialogProps?.onCopyLink();
      await Promise.resolve();
    });
    expect(hook.result.current.openError).toBe('Could not copy the link.');
    expect(hook.result.current.dialogProps).toBeNull();
  });

  it('clears the previous error when the next open starts, even one that opens nothing', async () => {
    const { hook, apiService } = setup();
    apiService.getOpenLinks.mockResolvedValue(null);
    act(() => hook.result.current.onOpenAttachment(A1, MESSAGE));
    await act(async () => {
      hook.result.current.dialogProps?.onOpenFile('web');
      await Promise.resolve();
    });
    expect(hook.result.current.openError).not.toBeNull();
    act(() => hook.result.current.onOpenAttachment(A2, MESSAGE));
    expect(hook.result.current.openError).toBeNull();
  });

  it('clears the error on dismiss and leaves it when nothing failed (negative)', async () => {
    const { hook, apiService } = setup();
    apiService.getOpenLinks.mockResolvedValue(null);
    act(() => hook.result.current.onOpenAttachment(A1, MESSAGE));
    await act(async () => {
      hook.result.current.dialogProps?.onOpenFile('web');
      await Promise.resolve();
    });
    act(() => hook.result.current.dismissOpenError());
    expect(hook.result.current.openError).toBeNull();

    apiService.getOpenLinks.mockResolvedValue({ webUrl: 'https://sp/web' });
    act(() => hook.result.current.onOpenAttachment(A1, MESSAGE));
    await act(async () => {
      hook.result.current.dialogProps?.onOpenFile('web');
      await Promise.resolve();
    });
    expect(hook.result.current.openError).toBeNull();
    expect(hook.result.current.dialogProps).toMatchObject({ documentId: 'doc-1' });
  });
});

describe('toAttachmentItem', () => {
  it('maps a message attachment to a list item', () => {
    expect(toAttachmentItem({ id: 'x', documentId: 'd', fileName: 'f.pdf', attachmentType: 100000000 })).toEqual({
      attachmentId: 'x',
      name: 'f.pdf',
      attachmentType: 100000000,
      documentId: 'd',
      documentName: 'f.pdf',
    });
    expect(toAttachmentItem({ id: 'y' })).toMatchObject({ name: 'Attachment', documentId: null, documentName: null });
  });
});
