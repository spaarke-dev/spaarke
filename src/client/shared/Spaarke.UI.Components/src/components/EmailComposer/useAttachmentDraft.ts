/**
 * useAttachmentDraft.ts - the attachments of a small message composer that keeps them in local state.
 *
 * Shared by the conversation compose bar (`ConversationView`) and the timeline compose box (`TimelineComposeBox`). The
 * picker, file gate, upload and discard pipeline is `useComposerAttachments` (the email composer runs it too, over its own
 * reducer); this hook adds what those two have in common on top of it: the list, the document pick, and what happens to
 * the files when a send settles. `<AttachmentDraftSection />` renders it.
 *
 * Context-agnostic (ADR-012) and React 16/17 compatible (ADR-022).
 */
import * as React from 'react';
import type { IAttachmentNotAttached } from '../../services/communicationApi';
import { SendCommunicationError } from '../../services/communicationApi';
import { cleanGuid } from '../../utils/guid';
import { useFocusReturn } from '../../utils/focusReturn';
import { ATTACHMENT_MAX_COUNT, ATTACHMENT_MAX_TOTAL_BYTES } from './EmailComposer.reducer';
import type { IAttachmentItem, IPickedRecord, IUploadedLocalAttachment } from './EmailComposer.types';
import { mayHaveBeenSent, toSendRequestError } from './describeSendFailure';
import { holdUploads, keepUploads } from './uploadDiscard';
import { DOCUMENT_LOGICAL_NAME, useComposerAttachments } from './useComposerAttachments';

/** How many not-attached file names the notice spells out before it says "and N more". */
const MAX_NAMES_IN_NOT_ATTACHED_NOTICE = 5;

/** One file a send reported as not attached. */
export interface INotAttachedFile {
  /** The list item that is kept for it; absent when the server named a document this composer did not send. */
  itemId?: string;
  name: string;
}

/** The sentence for a message that was sent without some of its files. */
export function describeNotAttached(files: readonly INotAttachedFile[]): string {
  const names = files.map(f => f.name);
  const shown = names.slice(0, MAX_NAMES_IN_NOT_ATTACHED_NOTICE).join(', ');
  const rest = names.length - MAX_NAMES_IN_NOT_ATTACHED_NOTICE;
  const summary = rest > 0 ? `${shown} and ${rest} more` : shown;
  return `Sent, but not attached: ${summary}. The files are kept so you can send them again.`;
}

export interface IUseAttachmentDraftOptions {
  /** Host upload of a picked file to a `sprk_document`. Absent: "From this computer" is not offered. */
  onUploadLocalAttachment?: (file: File) => Promise<IUploadedLocalAttachment>;
  /** Host record picker, called for a `sprk_document`. Absent: "Spaarke document" is not offered. */
  onLookupRecord?: (entityType: string) => Promise<IPickedRecord | null>;
  /**
   * What becomes of a local upload once a send attached it. `discard`: a Message, whose files the server copies, so the
   * temporary upload is removed. `keep`: an email, whose attachment row names the uploaded document itself.
   */
  uploadsAfterSend: 'discard' | 'keep';
  /** The composer's root element: where focus goes when the attach button cannot take it back after a document pick. */
  getRoot: () => HTMLElement | null;
  /** Component name for log lines. */
  logTag: string;
}

export interface IAttachmentDraft {
  items: IAttachmentItem[];
  /** The attached files that have a document and can be sent. */
  readyItems: IAttachmentItem[];
  /** The same, read at call time (for a send that must not use a stale closure). */
  getReadyItems: () => IAttachmentItem[];
  /** True while a picked file is still uploading: a send must wait. */
  uploading: boolean;
  /** Ids of the items the last send reported as not attached. */
  notAttachedIds: ReadonlySet<string>;
  canAttachLocal: boolean;
  canAttachDocument: boolean;
  attachButtonRef: React.RefObject<HTMLButtonElement>;
  pickDocument: () => void;
  /** The pick and upload pipeline of `useComposerAttachments` that the section renders. */
  pipeline: Pick<
    ReturnType<typeof useComposerAttachments>,
    | 'fileInputRef'
    | 'resolvingIds'
    | 'uploadError'
    | 'pickErrors'
    | 'handleFilesPicked'
    | 'openFilePicker'
    | 'removeAttachment'
  >;
  /**
   * Run one send with the ready files' document ids. When it resolves, the attached files leave the list and the ones the
   * result names as not attached stay, marked; those are returned. When it throws, every file stays and the error is
   * rethrown.
   */
  send: (
    run: (documentIds: string[]) => Promise<{ attachmentsNotAttached?: IAttachmentNotAttached[] } | undefined | void>
  ) => Promise<INotAttachedFile[]>;
}

export function useAttachmentDraft(options: IUseAttachmentDraftOptions): IAttachmentDraft {
  const { onUploadLocalAttachment, onLookupRecord, uploadsAfterSend, getRoot, logTag } = options;

  const [items, setItems] = React.useState<IAttachmentItem[]>([]);
  const [notAttachedIds, setNotAttachedIds] = React.useState<ReadonlySet<string>>(() => new Set());
  const itemsRef = React.useRef(items);
  itemsRef.current = items;

  const addItem = React.useCallback(
    // The same item twice (the same document picked again) is one attachment.
    (item: IAttachmentItem) => setItems(prev => (prev.some(a => a.id === item.id) ? prev : [...prev, item])),
    []
  );
  const removeItem = React.useCallback((id: string) => {
    setItems(prev => prev.filter(a => a.id !== id));
    setNotAttachedIds(prev => {
      if (!prev.has(id)) return prev;
      const next = new Set(prev);
      next.delete(id);
      return next;
    });
  }, []);
  const resolveItem = React.useCallback(
    (id: string, res: IUploadedLocalAttachment) =>
      setItems(prev =>
        prev.map(a =>
          a.id === id
            ? {
                ...a,
                documentId: res.documentId,
                driveItemId: res.driveItemId ?? a.driveItemId,
                linkUrl: res.linkUrl ?? a.linkUrl,
                discard: res.discard ?? a.discard,
              }
            : a
        )
      ),
    []
  );
  const {
    fileInputRef,
    resolvingIds,
    uploadError,
    pickErrors,
    handleFilesPicked,
    openFilePicker,
    addPickedDocument,
    removeAttachment,
    discardAttachmentUpload,
  } = useComposerAttachments({
    items,
    addItem,
    removeItem,
    resolveItem,
    onUploadLocalAttachment,
    limits: { maxCount: ATTACHMENT_MAX_COUNT, maxTotalBytes: ATTACHMENT_MAX_TOTAL_BYTES },
  });

  const mountedRef = React.useRef(true);
  React.useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  // Leaving with files still listed: their temporary uploads will never be sent, so remove them (an existing Spaarke
  // document has no `discard` and is never touched). Each upload is discarded at most once.
  React.useEffect(
    () => () => {
      for (const a of itemsRef.current) discardAttachmentUpload(a.documentId, a.discard);
    },
    [discardAttachmentUpload]
  );

  // Cast once so the ref is a valid `ref` prop under React 18 and 19 types (see `useComposerAttachments.fileInputRef`).
  const buttonRef = React.useRef<HTMLButtonElement>(null);
  const attachButtonRef = buttonRef as React.RefObject<HTMLButtonElement>;
  // The platform lookup pane hands focus elsewhere when it closes; the email composer uses the same helper.
  const returnFocus = useFocusReturn({ getRoot, getFallback: getRoot });

  const pickDocument = React.useCallback(() => {
    if (!onLookupRecord) return;
    onLookupRecord(DOCUMENT_LOGICAL_NAME).then(
      picked => {
        returnFocus(buttonRef.current);
        if (picked && picked.entityType === DOCUMENT_LOGICAL_NAME && picked.id && mountedRef.current) {
          addPickedDocument(picked);
        }
      },
      (err: unknown) => {
        returnFocus(buttonRef.current);
        console.warn(`[${logTag}] document lookup failed:`, err);
      }
    );
  }, [onLookupRecord, returnFocus, addPickedDocument, logTag]);

  const getReadyItems = React.useCallback(() => itemsRef.current.filter(a => !!a.documentId), []);

  const send = React.useCallback<IAttachmentDraft['send']>(
    async run => {
      const sending = getReadyItems();
      const discards = sending.map(a => a.discard);
      // Hold the uploads this send carries until it settles: the server is reading them. If the composer unmounts
      // meanwhile, its cleanup asks for them to be discarded; the hold defers that until the outcome is known
      // (`uploadDiscard`: a deferred delete runs at release unless the uploads were kept).
      const hold = holdUploads(discards);
      try {
        const result = await run(sending.map(a => a.documentId as string));
        const reported = (result ? result.attachmentsNotAttached : undefined) ?? [];
        const reportedKeys = new Set(reported.map(n => cleanGuid(n.documentId)));
        const isNotAttached = (a: IAttachmentItem) => reportedKeys.has(cleanGuid(a.documentId));
        const attached = sending.filter(a => !isNotAttached(a));
        // A file reported as not attached keeps its upload so the user can send it again. This runs even if the composer
        // unmounted meanwhile.
        if (uploadsAfterSend === 'keep') keepUploads(attached.map(a => a.discard));
        else for (const a of attached) discardAttachmentUpload(a.documentId, a.discard);

        if (mountedRef.current) {
          const attachedIds = new Set(attached.map(a => a.id));
          setItems(prev => prev.filter(a => !attachedIds.has(a.id)));
          setNotAttachedIds(new Set(sending.filter(isNotAttached).map(a => a.id)));
        }
        return reported.map(n => {
          const item = sending.find(a => cleanGuid(a.documentId) === cleanGuid(n.documentId));
          // The server names the stored file, which was renamed if its name was taken: show the name the user picked.
          const name = item?.source === 'local' ? item.fileName : n.fileName || item?.fileName;
          return { itemId: item?.id, name: name || 'A file' };
        });
      } catch (err) {
        if (uploadsAfterSend === 'keep') {
          // The email may have gone out (no response, 5xx) and its attachment row would name these documents.
          if (mayHaveBeenSent(toSendRequestError(err))) keepUploads(discards);
        } else if (!mountedRef.current) {
          // Nobody can resend these files. When the server refused the send (a 4xx) the deferred discard may run at
          // release; when it may have gone out, the server may still be copying them, so they are kept.
          const refused = err instanceof SendCommunicationError && err.status >= 400 && err.status < 500;
          if (!refused) keepUploads(discards);
        }
        throw err;
      } finally {
        hold.release();
      }
    },
    [getReadyItems, uploadsAfterSend, discardAttachmentUpload]
  );

  return {
    items,
    readyItems: items.filter(a => !!a.documentId),
    getReadyItems,
    uploading: resolvingIds.size > 0,
    notAttachedIds,
    canAttachLocal: !!onUploadLocalAttachment,
    canAttachDocument: !!onLookupRecord,
    attachButtonRef,
    pickDocument,
    pipeline: {
      fileInputRef,
      resolvingIds,
      uploadError,
      pickErrors,
      handleFilesPicked,
      openFilePicker,
      removeAttachment,
    },
    send,
  };
}
