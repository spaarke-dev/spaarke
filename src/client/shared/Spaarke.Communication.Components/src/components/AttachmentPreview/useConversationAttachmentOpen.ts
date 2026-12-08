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

/** Host inputs: everything `useAttachmentPreview` takes except `items`, which this hook owns. */
export type IUseConversationAttachmentOpenOptions = Omit<IUseAttachmentPreviewOptions, 'items'>;

export interface IUseConversationAttachmentOpenResult {
  /** Pass to `ConversationView.onOpenAttachment`. */
  onOpenAttachment: (attachment: IConversationAttachment, message: IConversationAttachmentMessage) => void;
  /** Props for `<RichFilePreviewDialog>`; `null` while nothing is previewed. */
  dialogProps: IAttachmentPreviewDialogProps | null;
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
  const { handleRowActivate, dialogProps } = useAttachmentPreview({ ...opts, items });

  const onOpenAttachment = React.useCallback(
    (attachment: IConversationAttachment, message: IConversationAttachmentMessage): void => {
      if (!attachment.documentId) return;
      // Browse list = this message's attachments that resolve to a document (the chips that have an Open button).
      const documented = (message.attachments ?? []).filter(a => !!a.documentId).map(toAttachmentItem);
      const clicked = toAttachmentItem(attachment);
      // Keep the clicked attachment in the list even if the message object does not list it (defensive).
      const list = documented.some(i => i.documentId === clicked.documentId) ? documented : [...documented, clicked];
      setItems(list);
      handleRowActivate(list.find(i => i.documentId === clicked.documentId) ?? clicked);
    },
    [handleRowActivate]
  );

  return { onOpenAttachment, dialogProps };
}
