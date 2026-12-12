/**
 * Documents — the record's documents (R3 task 054, FR-24; moved from R3's record-detail modal into the template, task 005).
 *
 * The shared `DocumentLibrary` on the record's task 031 route (`/api/v1/external/{root}/{id}/documents`): list, download,
 * version history, upload (gated by `uploadOverride` below) and delete-own (the creator stamp against `/me`). Download
 * needs only Read, which opening the record already required. The props, the requests and the texts are R3's. Since R4
 * task 023c the list itself is the shared grid (`RECORD_DOCUMENTS_GRID`), with Download / Version history / Delete as its
 * row actions.
 *
 * Refresh (or Try again) remounts the library, which re-reads the list.
 *
 * UPLOAD (task 004, FR-03; task 009). When the record's config lists Upload, the button in this card's header is the entry
 * point: the library offers it through `offerAction('upload')` (shown under the same rule as its own button, which it then
 * does not draw), the template hands it back as `headerActions`, and the library renders the upload dialog (a
 * `FormModal`) itself, inside this section, so the dialog is a descendant of the record modal. An upload in flight holds
 * browsing, Close and Refresh (`onBusyChange`).
 *
 * WHO MAY UPLOAD (task 006, FR-06 / FR-07). Inside the template the library offers Upload only when `createRightOf`
 * (recordAccess.ts) says `true`: the list's `canCreate`, and for a level-decided project caller the `/me` level
 * (`uploadOverride`) agreeing with it. Otherwise the card shows the template's read-only line (`readOnlyNote`).
 *
 * OPEN (task 013, owner 2026-11-14). In the record template a document's name opens that document's record in a child modal
 * over this record (`useChildRecordOpener`; `RecordDocumentList.onOpenDocument`); it names no section to re-read, since a document record cannot
 * change this list and a re-read would remount the library and lose the grid's sort. Inside a child record there is no
 * opener (one child level only; no child template lists a Documents section, so this does not arise), and a name's click
 * would do nothing: the shared grid always draws the name as a link. The Project page, outside any template, opens the
 * document through the shell's opener (`useOpenRecord`) instead. A service request's document is read through this list,
 * not the module fetch (#3713; `LIST_READ_DOCUMENT_ROOTS` below).
 */
import * as React from 'react';
import type { CallerIdentity } from '../../../api/delete-own';
import { getRecordDocuments, type DocumentRoot, type ODataDocument } from '../../../api/web-api-client';
import { DOCUMENT_LISTED_UNDER, documentRequestOnlyParent, type DetailRecord } from '../../detail/RecordDetailFields';
import { RecordNotFoundError, type RecordReader } from '../recordReads';
import type { ExternalUserContextResponse } from '../../../auth/bff-client';
import { canUpload as levelCanUpload } from '../../../hooks/useAccessLevel';
import { decidingLevelOf } from '../recordAccess';
import { DocumentLibrary } from '../../DocumentLibrary';
import { useChildRecordOpener, type ChildRecordSource } from '../childRecord';
import type { CreateActionReporter } from '../../createAction';
import type { RecordSectionContext } from '../recordTemplate.types';
import { RecordSectionCard } from './RecordSectionCard';

/**
 * Whether the host decides the Upload control. Only a project does: its level is in `/me`. Every other record leaves it
 * to `DocumentLibrary`, which follows the BFF's `canCreate` on that record's document list (the right the upload route
 * checks - a ViewOnly reader of a matter or work assignment is not offered an upload that can only fail; a service
 * request's requester always holds Create). The server still enforces Create on every upload.
 */
export function uploadOverride(
  root: DocumentRoot,
  id: string,
  context: ExternalUserContextResponse | null
): boolean | undefined {
  // Task 036 fix round 1: a per-record caller's level says only what they may see; the list's `canCreate` decides. Task
  // 006: the level is the one `decidingLevelOf` finds (shared with the event list; unchanged rule: an unknown
  // `/me` or a missing entry is View Only); with none (not a project, a per-record caller) the list decides.
  const level = decidingLevelOf(root, id, context);
  return level === undefined ? undefined : levelCanUpload(level);
}

export interface RecordDocumentListProps {
  root: DocumentRoot;
  recordId: string;
  callerContext: ExternalUserContextResponse | null;
  caller: CallerIdentity | null;
  refreshSignal: number;
  /** Offer the template's Upload instead of drawing the library's own button (the record template, task 004 / 009). */
  onCreateActionChange?: CreateActionReporter;
  /** Report an upload in flight, so the record modal holds. */
  onBusyChange?: (busy: boolean) => void;
  /** Open a document's record over the shown record (the Documents section only; see OPEN above). */
  onOpenDocument?: (documentId: string, trigger: HTMLElement | null) => void;
}

/** The R3 documents block: `DocumentLibrary` with R3's props, under R3's test id. Used by the Documents section. */
export const RecordDocumentList: React.FC<RecordDocumentListProps> = ({
  root,
  recordId,
  callerContext,
  caller,
  refreshSignal,
  onCreateActionChange,
  onBusyChange,
  onOpenDocument,
}) => (
  <div data-testid="record-detail-documents">
    <DocumentLibrary
      key={refreshSignal}
      root={root}
      recordId={recordId}
      canUpload={uploadOverride(root, recordId, callerContext)}
      canDownload
      caller={caller}
      writeAccessPerRecord={callerContext?.writeAccessPerRecord === true}
      onCreateActionChange={onCreateActionChange}
      onBusyChange={onBusyChange}
      onOpenDocument={onOpenDocument}
    />
  </div>
);

/**
 * The roots whose documents the opened document record reads through this list (#3713). The document record otherwise reads
 * itself through the module fetch seam, and the documents module reached a document only through a project, matter or work
 * assignment (its scope dimensions). A document filed only on a service request was therefore listed here (the request's own
 * route) but opened as "no access". A service request is a core record and never a contact access root (uac-r2 task 028),
 * so the fix is this per-opening read (R4 task 015's pattern). D-57 (#3734) later let the module LIST the caller's own
 * requests' documents, but such a document is still opened and downloaded through the request's own routes (uac-r2 ruling
 * 2026-12-05; `gridDocumentSource` below). The other roots keep the module read, which also gives the parent links and the
 * file type.
 */
export const LIST_READ_DOCUMENT_ROOTS: ReadonlySet<DocumentRoot> = new Set<DocumentRoot>(['servicerequests']);

/**
 * D-57 (#3734). How the workspace Documents grid opens one of its rows. A row listed only through one of the caller's own
 * service requests (`documentRequestOnlyParent`) is read through that request's document list, as when it is opened from the
 * request's Documents section (#3713): no module record read, no Copy link, and Download / Preview through the request's
 * route (`DOCUMENT_LISTED_UNDER`). Every other row: undefined, so it reads itself through the module, as before.
 */
export function gridDocumentSource(row: DetailRecord): ChildRecordSource | undefined {
  const requestId = documentRequestOnlyParent(row);
  return requestId ? { read: readDocumentFromList('servicerequests', requestId), linkable: false } : undefined;
}

/**
 * A document record built from a row of a record's document list (#3713): the columns the document template shows that the
 * list carries (name, type, created, `hasFile`), and the record it was listed under (`DOCUMENT_LISTED_UNDER`), so Download and
 * Preview go through that record's documents route. The project, matter and work-assignment links are not on the list row,
 * so those Information rows show "—"; Preview decides by the name's extension (no `sprk_filetype` on the row).
 */
export function documentRecordFromListRow(row: ODataDocument, root: DocumentRoot, recordId: string): DetailRecord {
  return {
    sprk_documentid: row.sprk_documentid,
    sprk_documentname: row.sprk_name,
    sprk_documenttype: row.sprk_documenttype ?? null,
    createdon: row.createdon ?? null,
    ...(typeof row.hasFile === 'boolean' ? { hasFile: row.hasFile } : {}),
    [DOCUMENT_LISTED_UNDER]: { root, id: recordId },
  };
}

/**
 * Reads one document again through the record's document list (Refresh, and the first opening): the row with that id, or
 * "not found" when the list no longer has it. A refused list (403) is "no access", as any record read. A list cut at the
 * BFF's row cap (`truncated`) that lacks the row says nothing about whether the document still exists, so that is a
 * retryable "could not be loaded", never "not found".
 */
export function readDocumentFromList(root: DocumentRoot, recordId: string): RecordReader {
  return async (documentId: string) => {
    const list = await getRecordDocuments(root, recordId);
    const row = list.items.find(d => d.sprk_documentid.toLowerCase() === documentId.toLowerCase());
    if (!row && list.truncated) throw new Error('document not in a truncated list');
    if (!row) throw new RecordNotFoundError('document not in the list');
    return documentRecordFromListRow(row, root, recordId);
  };
}

export const DocumentsSection: React.FC<RecordSectionContext> = ({
  detail,
  recordId,
  callerContext,
  caller,
  refreshSignal,
  onBusyChange,
  offerAction,
  headerActions,
  readOnlyNote,
}) => {
  const openChild = useChildRecordOpener();
  const root = detail.documentsRoot;
  const openDocument = React.useMemo(() => {
    if (!openChild) return undefined;
    // A `?record=document:` link reads the document on its own, which these roots cannot: no Copy link is offered for it.
    const source =
      root && LIST_READ_DOCUMENT_ROOTS.has(root)
        ? { read: readDocumentFromList(root, recordId), linkable: false }
        : undefined;
    return (documentId: string, trigger: HTMLElement | null): void =>
      openChild('sprk_document', documentId, trigger, undefined, source);
  }, [openChild, root, recordId]);
  // A record with no documents route has no Documents section (no config lists one; this keeps a wrong config inert).
  if (!detail.documentsRoot) return null;
  return (
    <RecordSectionCard id="documents" actions={headerActions} note={readOnlyNote}>
      <RecordDocumentList
        root={detail.documentsRoot}
        recordId={recordId}
        callerContext={callerContext}
        caller={caller}
        refreshSignal={refreshSignal}
        onCreateActionChange={offerAction('upload')}
        onBusyChange={onBusyChange}
        onOpenDocument={openDocument}
      />
    </RecordSectionCard>
  );
};
