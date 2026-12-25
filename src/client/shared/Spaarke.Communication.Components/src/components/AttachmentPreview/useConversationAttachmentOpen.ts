/**
 * `useConversationAttachmentOpen` — the "open a message attachment" adapter shared by the three conversation hosts
 * (SpaarkeAi workspace widget, the PCF, the code page; messaging-communication-app-r4 FR-10). It wraps
 * `useAttachmentPreview` (not a fork) so each host does not map `TimelineAttachment` to `IAttachmentItem` itself.
 *
 * `ConversationView` calls `onOpenAttachment(attachment, message)` for a chip that has a `documentId`. This hook
 * sets the browse list to that MESSAGE's documented attachments (prev/next in the dialog stays inside the message),
 * previews the clicked one, and returns the props for `<RichFilePreviewDialog {...dialogProps} />`, which the host
 * renders exactly as `EmailReadingAttachments` does. An attachment without a `documentId` opens nothing.
 *
 * It also owns the open-failure message, which the three hosts each kept as a copy (#2866): a failed "Open in desktop",
 * "Open in web" or "Copy link" sets `openError` and closes the preview (the host shows the error in a bar behind the
 * dialog), and every new open clears it first. The host renders the bar from `openError` and dismisses it with
 * `dismissOpenError`.
 *
 * Opening goes only through the existing `/api/documents/{id}/preview-url` and `/open-links` routes (via the
 * host's `apiService`), as the caller; nothing is cached across users.
 *
 * React 16-safe and free of `@spaarke/ui-components` imports, for the reason `useAttachmentPreview` documents: the
 * PCF cannot import that package's barrel. The attachment and message shapes are structural, so
 * `TimelineAttachment` / `TimelineMessage` are accepted as they are.
 */
import * as React from 'react';
import type { IAttachmentItem } from '../../logic/attachments/types';
import { useAttachmentPreview } from './useAttachmentPreview';
import type { IAttachmentPreviewDialogProps, IUseAttachmentPreviewOptions } from './useAttachmentPreview';

/** The part of `TimelineAttachment` (`@spaarke/ui-components`) this adapter reads. */
export interface IConversationAttachment {
  /** `sprk_communicationattachment` id. */
  id: string;
  /** `sprk_document` GUID; absent when the attachment did not resolve to a governed document. */
  documentId?: string;
  fileName?: string;
  attachmentType?: number;
}

/** The part of `TimelineMessage` this adapter reads. */
export interface IConversationAttachmentMessage {
  attachments: IConversationAttachment[];
}

/**
 * Host inputs: everything `useAttachmentPreview` takes except `items` and the open-failure wiring
 * (`onOpenDesktopError`, `onOpenError`, `closeOnOpenDesktopError`), which this hook owns.
 */
export type IUseConversationAttachmentOpenOptions = Omit<
  IUseAttachmentPreviewOptions,
  'items' | 'onOpenDesktopError' | 'onOpenError' | 'closeOnOpenDesktopError'
>;

export interface IUseConversationAttachmentOpenResult {
  /** Pass to `ConversationView.onOpenAttachment`. */
  onOpenAttachment: (attachment: IConversationAttachment, message: IConversationAttachmentMessage) => void;
  /** Props for `<RichFilePreviewDialog>`; `null` while nothing is previewed. */
  dialogProps: IAttachmentPreviewDialogProps | null;
  /** The last open failure's plain message, for the host's error bar; `null` when there is none. */
  openError: string | null;
  /** Clears `openError` (the error bar's Dismiss). */
  dismissOpenError: () => void;
}

/** Map a message attachment to the list item the preview hook reads. Exported for hosts that need the same mapping. */
export function toAttachmentItem(attachment: IConversationAttachment): IAttachmentItem {
  const name = attachment.fileName ?? 'Attachment';
  return {
    attachmentId: attachment.id,
    name,
    attachmentType: attachment.attachmentType ?? null,
    documentId: attachment.documentId ?? null,
    documentName: attachment.fileName ?? null,
  };
}

export function useConversationAttachmentOpen(
  opts: IUseConversationAttachmentOpenOptions
): IUseConversationAttachmentOpenResult {
  const [items, setItems] = React.useState<IAttachmentItem[]>([]);
  const [openError, setOpenError] = React.useState<string | null>(null);
  const { handleRowActivate, dialogProps } = useAttachmentPreview({
    ...opts,
    items,
    onOpenDesktopError: setOpenError,
    onOpenError: setOpenError,
    // The host's error bar renders behind the dialog; close the preview so the message is not hidden behind it.
    closeOnOpenDesktopError: true,
  });

  const onOpenAttachment = React.useCallback(
    (attachment: IConversationAttachment, message: IConversationAttachmentMessage): void => {
      // A new open starts clean: the previous failure's bar is cleared before the next attempt.
      setOpenError(null);
      if (!attachment.documentId) return;
      // Browse list = this message's attachments that resolve to a document (the chips that have an Open button).
      const documented = message.attachments.filter(a => !!a.documentId).map(toAttachmentItem);
      const clicked = toAttachmentItem(attachment);
      // Keep the clicked attachment in the list even if the message object does not list it (defensive).
      const list = documented.some(i => i.documentId === clicked.documentId) ? documented : [...documented, clicked];
      setItems(list);
      handleRowActivate(list.find(i => i.documentId === clicked.documentId) ?? clicked);
    },
    [handleRowActivate]
  );

  const dismissOpenError = React.useCallback(() => setOpenError(null), []);

  return { onOpenAttachment, dialogProps, openError, dismissOpenError };
}
