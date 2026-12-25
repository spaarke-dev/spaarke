/**
 * useComposerAttachments.ts - the one attach pipeline both composers share (messaging-communication-app-r4 task 010, FR-03).
 *
 * Lifted out of `EmailComposer.tsx` so the email composer and the conversation compose bar (`ConversationView`) run the
 * SAME picker, file gate, upload and discard logic. Nothing here is new behaviour for email: the code is the email
 * composer's own (local-file pick -> `validateLocalAttachmentFile` -> upload to a `sprk_document` through the host's
 * `onUploadLocalAttachment` -> patch the item with its `documentId` and `discard`; removing an item discards the upload
 * it made; an upload that finishes after its file was removed or the composer left is discarded on arrival).
 *
 * The hook does not own the attachment LIST. The email composer keeps it in its reducer (`state.attachments`, with the
 * dirty flag, wizard restore and send validation around it); the conversation bar keeps it in `useState`. Each passes
 * `items` plus three store callbacks, so the pipeline is the same and the storage stays where it was.
 *
 * Context-agnostic (ADR-012) and React 16/17 compatible (ADR-022): hooks that exist in 16.14 only.
 */
import * as React from 'react';
import type { IAttachmentItem, IPickedRecord, IUploadedLocalAttachment } from './EmailComposer.types';
import { validateLocalAttachmentFile } from './EmailComposer.reducer';
import { discardUpload } from './uploadDiscard';
import { cleanGuid } from '../../utils/guid';

/** The Dataverse logical name of a governed Document: the host's record lookup is asked for this type to attach one. */
export const DOCUMENT_LOGICAL_NAME = 'sprk_document';

/**
 * The attachment item for a Spaarke document the user picked through the host's record lookup (`onLookupRecord`
 * called with {@link DOCUMENT_LOGICAL_NAME}). The one place a pick becomes an item, for email and for conversations.
 */
export function pickedDocumentToAttachmentItem(picked: IPickedRecord): IAttachmentItem {
  return {
    id: `doc:${picked.id}`,
    source: 'related',
    fileName: picked.name,
    sizeBytes: picked.sizeBytes ?? 0,
    documentId: picked.id,
    linkUrl: picked.url,
    selected: true,
    linkSelected: false,
  };
}

/** Pick-time caps for a composer that enforces them as files are added (the email composer validates at send instead). */
export interface IComposerAttachmentLimits {
  /** Most attachments in one message. */
  maxCount: number;
  /** Most bytes across all attachments of one message. */
  maxTotalBytes: number;
}

export interface IUseComposerAttachmentsOptions {
  /** The current attachments, wherever the composer keeps them. */
  items: readonly IAttachmentItem[];
  /** Append an item to the composer's list. */
  addItem: (item: IAttachmentItem) => void;
  /** Take an item off the composer's list. */
  removeItem: (id: string) => void;
  /** Patch an item with the document its upload created. */
  resolveItem: (id: string, uploaded: IUploadedLocalAttachment) => void;
  /** Host upload of a picked file to a `sprk_document`. Absent: local files cannot be attached. */
  onUploadLocalAttachment?: (file: File) => Promise<IUploadedLocalAttachment>;
  /**
   * True for a document a send may have carried; its upload is never discarded (email: a sent email's attachment row
   * would be silently unlinked). Absent: nothing is kept.
   */
  isKept?: (documentId: string) => boolean;
  /** Pick-time caps. Absent: no cap is enforced as files are added. */
  limits?: IComposerAttachmentLimits;
}

export interface IUseComposerAttachmentsResult {
  /**
   * Attach to the hidden `<input type="file">` the composer renders, as its `ref` only. Typed `RefObject<HTMLInputElement>` so it
   * is a valid `ref` under both React 18 types (`LegacyRef`: the decisions widget and PCF hosts) and React 19 types. Under
   * React 19 types that reads as never null, which is not true before mount: open the picker with `openFilePicker`, never
   * through this ref's `current`.
   */
  fileInputRef: React.RefObject<HTMLInputElement>;
  /** Ids of local files whose upload is still running. */
  resolvingIds: ReadonlySet<string>;
  /** The last upload failure, or undefined. */
  uploadError: string | undefined;
  /** Why the last pick was (partly) refused: one message per refused file. */
  pickErrors: string[];
  /** `onChange` of the file input. */
  handleFilesPicked: (e: React.ChangeEvent<HTMLInputElement>) => void;
  /** Open the system file picker. */
  openFilePicker: () => void;
  /** Add a picked document through the pick-time caps (the host's document lookup result). */
  addPickedDocument: (picked: IPickedRecord) => boolean;
  /** Add an item, and upload it when it is a local file. */
  addAttachment: (item: IAttachmentItem) => void;
  /** Remove an item and discard the upload made for it (a picked or host-passed document is only taken off). */
  removeAttachment: (id: string) => void;
  /** Discard one upload through `uploadDiscard.ts` (skipped when `isKept` says a send may have carried it). */
  discardAttachmentUpload: (documentId: string | undefined, discard: (() => Promise<void>) | undefined) => void;
  /** Mark a local file whose upload is still running as abandoned: the document it creates is discarded on arrival. */
  abandonPendingUpload: (id: string) => void;
}

/**
 * Source of local-file item ids. An id built from the file's name, size and the list length repeats after a remove
 * (pick X, pick b.pdf, remove X, pick b.pdf), and two chips then share one id, so one upload's result, removal or discard
 * lands on the other. A monotonic counter never repeats. It is module-level (not per mount) so an id a wizard restored
 * from an earlier mount is never reissued.
 */
let localItemSeq = 0;

function megabytes(bytes: number): string {
  return `${(bytes / (1024 * 1024)).toFixed(0)} MB`;
}

/** Why one more file of `size` bytes cannot join `count` files holding `bytes` bytes, or null when it fits. */
function limitRejection(
  name: string,
  size: number,
  count: number,
  bytes: number,
  limits: IComposerAttachmentLimits | undefined
): string | null {
  if (!limits) return null;
  const label = name && name.trim() ? name : 'File';
  if (count + 1 > limits.maxCount) {
    return `${label} was not added: a message can carry at most ${limits.maxCount} attachments.`;
  }
  if (bytes + size > limits.maxTotalBytes) {
    return `${label} was not added: the attachments would exceed the ${megabytes(limits.maxTotalBytes)} total limit.`;
  }
  return null;
}

export function useComposerAttachments(options: IUseComposerAttachmentsOptions): IUseComposerAttachmentsResult {
  const { items, addItem, removeItem, resolveItem, onUploadLocalAttachment, limits } = options;

  // The freshest list and callbacks without re-creating the handlers (the email composer's `stateRef` idiom).
  const itemsRef = React.useRef(items);
  itemsRef.current = items;
  const resolveItemRef = React.useRef(resolveItem);
  resolveItemRef.current = resolveItem;
  const removeItemRef = React.useRef(removeItem);
  removeItemRef.current = removeItem;
  const isKeptRef = React.useRef(options.isKept);
  isKeptRef.current = options.isKept;
  const limitsRef = React.useRef(limits);
  limitsRef.current = limits;

  // Nullable inside the hook (the input is absent before mount). React 19 types return RefObject<T | null> here and
  // React 18 types RefObject<T>; the exported `fileInputRef` is cast once so it is a valid `ref` prop in both.
  const inputRef = React.useRef<HTMLInputElement>(null);
  const fileInputRef = inputRef as React.RefObject<HTMLInputElement>;
  const [pickErrors, setPickErrors] = React.useState<string[]>([]);
  const [resolvingIds, setResolvingIds] = React.useState<ReadonlySet<string>>(() => new Set());
  const [uploadError, setUploadError] = React.useState<string | undefined>();
  // Attachments whose upload was still running when the user removed them or abandoned the draft: the document such an
  // upload creates is deleted when it arrives (its id never reached the draft, the host or a send).
  const removedWhileUploadingRef = React.useRef(new Set<string>());

  const mountedRef = React.useRef(true);
  React.useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  const discardAttachmentUpload = React.useCallback(
    (documentId: string | undefined, discard: (() => Promise<void>) | undefined) => {
      if (!discard || (documentId && isKeptRef.current?.(documentId))) return;
      discardUpload(discard);
    },
    []
  );

  const addAttachment = React.useCallback(
    (item: IAttachmentItem) => {
      addItem(item);
      if (item.source !== 'local' || !item.file || !onUploadLocalAttachment) return;
      const file = item.file;
      setUploadError(undefined);
      setResolvingIds(prev => new Set(prev).add(item.id));
      onUploadLocalAttachment(file)
        .then(res => {
          if (!mountedRef.current || removedWhileUploadingRef.current.has(item.id)) {
            // Nobody will ever reference this document: the composer is gone or discarded, or the file was removed
            // while it uploaded. (A wizard step that unmounts mid-upload uploads the file again itself.)
            removedWhileUploadingRef.current.delete(item.id);
            discardAttachmentUpload(res.documentId, res.discard);
            return;
          }
          resolveItemRef.current(item.id, res);
        })
        .catch((err: unknown) => {
          if (!mountedRef.current) return;
          // The user already removed this file: there is nothing to drop and nothing to tell them.
          if (removedWhileUploadingRef.current.delete(item.id)) return;
          // Upload failed -> drop the unsendable item and surface a visible error. Never blocks sending the
          // already-resolved attachments.
          removeItemRef.current(item.id);
          setUploadError(`Could not attach ${item.fileName}: ${err instanceof Error ? err.message : 'upload failed'}.`);
        })
        .finally(() => {
          if (!mountedRef.current) return;
          setResolvingIds(prev => {
            const next = new Set(prev);
            next.delete(item.id);
            return next;
          });
        });
    },
    [addItem, onUploadLocalAttachment, discardAttachmentUpload]
  );

  // Local-file pick. The file gate (CHAT-ATTACHMENT-POLICY: 25 MB per file + the Communication allow-list) runs BEFORE
  // the file enters the list; a refused file is dropped and named (never silently), and so is one past a pick-time cap.
  const handleFilesPicked = React.useCallback(
    (e: React.ChangeEvent<HTMLInputElement>) => {
      const files = e.target.files;
      if (!files) return;
      const rejections: string[] = [];
      const current = itemsRef.current;
      let count = current.length;
      let bytes = current.reduce((sum, a) => sum + a.sizeBytes, 0);
      for (let i = 0; i < files.length; i += 1) {
        const file = files[i];
        const rejection = validateLocalAttachmentFile(file);
        if (rejection) {
          rejections.push(rejection.message);
          continue;
        }
        const overLimit = limitRejection(file.name, file.size, count, bytes, limitsRef.current);
        if (overLimit) {
          rejections.push(overLimit);
          continue;
        }
        addAttachment({
          id: `local:${(localItemSeq += 1)}`,
          source: 'local',
          fileName: file.name,
          sizeBytes: file.size,
          mimeType: file.type || undefined,
          file,
          selected: true,
        });
        count += 1;
        bytes += file.size;
      }
      setPickErrors(rejections);
      e.target.value = ''; // reset so re-selecting the same file fires onChange again
    },
    [addAttachment]
  );

  const openFilePicker = React.useCallback(() => inputRef.current?.click(), []);

  const addPickedDocument = React.useCallback(
    (picked: IPickedRecord): boolean => {
      const item = pickedDocumentToAttachmentItem(picked);
      const current = itemsRef.current;
      // The same document twice is one attachment.
      if (current.some(a => a.documentId && cleanGuid(a.documentId) === cleanGuid(item.documentId))) {
        setPickErrors([]);
        return false;
      }
      const overLimit = limitRejection(
        item.fileName,
        item.sizeBytes,
        current.length,
        current.reduce((sum, a) => sum + a.sizeBytes, 0),
        limitsRef.current
      );
      if (overLimit) {
        setPickErrors([overLimit]);
        return false;
      }
      setPickErrors([]);
      addItem(item);
      return true;
    },
    [addItem]
  );

  // Removing a file from the draft deletes the document this composer uploaded for it (remove-then-reattach leaves
  // nothing behind); a picked or carried document is only taken off.
  const removeAttachment = React.useCallback(
    (id: string) => {
      const item = itemsRef.current.find(a => a.id === id);
      if (item?.discard) {
        discardAttachmentUpload(item.documentId, item.discard);
      } else if (item?.source === 'local' && !item.documentId) {
        // Its upload may still be running: the document it creates is deleted when it arrives.
        removedWhileUploadingRef.current.add(id);
        // The removed file no longer counts as in flight, or it would block Send until its abandoned upload settles.
        setResolvingIds(prev => {
          if (!prev.has(id)) return prev;
          const next = new Set(prev);
          next.delete(id);
          return next;
        });
      }
      removeItem(id);
    },
    [removeItem, discardAttachmentUpload]
  );

  const abandonPendingUpload = React.useCallback((id: string) => {
    removedWhileUploadingRef.current.add(id);
  }, []);

  return {
    fileInputRef,
    resolvingIds,
    uploadError,
    pickErrors,
    handleFilesPicked,
    openFilePicker,
    addPickedDocument,
    addAttachment,
    removeAttachment,
    discardAttachmentUpload,
    abandonPendingUpload,
  };
}
