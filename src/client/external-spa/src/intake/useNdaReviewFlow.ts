/**
 * useNdaReviewFlow - the review path's request, upload and classify work behind the NDA wizard's last two steps
 * (spaarke-intake-pipeline-r1 task 021c-6; contract: projects/spaarke-intake-pipeline-r1/notes/021c-design.md section 8).
 *
 * The wizard shell unmounts a step when the requester leaves it, so everything that must survive Back lives here, in the
 * wizard: the chosen files, the request id, each file's upload and classification, the ticks and the reasons.
 *
 *   start()      Called when the "Choose what Legal reviews" step opens, and again by "Try again". Creates the request ONCE (its
 *                id is kept across Back), then uploads each file ONCE (one after another, through the existing document route),
 *                then classifies each uploaded file, at most {@link MAX_CONCURRENT_CLASSIFY} at a time. A file added after a
 *                first visit is picked up by the next start(); a file already started is never sent again.
 *   rows         One row per file for `DocumentSubjectPicker`; a row is pending until the file is uploaded and classified.
 *   selected     The ticked document ids. A suggested file is ticked once, when its classification arrives, so the requester's
 *                later choice is never undone.
 *
 * A failed classification is not fatal: the row says "Couldn't classify" and can still be ticked (the server classifies it
 * again when the run starts). A failed upload leaves the row "Not added" with a Retry.
 */
import * as React from 'react';
import {
  applySuggestedSelection,
  isRowSettled,
  type DocumentSubjectRow,
} from '@spaarke/ui-components/components/DocumentSubjectPicker';
import type { IUploadedFile } from '@spaarke/ui-components/components/FileUpload/fileUploadTypes';
import {
  MAX_SUBJECT_DOCUMENTS,
  classifyDocument,
  reviewErrorMessage,
  submitServiceRequest,
  uploadRequestDocument,
  type DocumentClassification,
} from '../api/intake-client';

/** Classify calls in flight at once (design section 1: the same limit the Console gate uses). */
export const MAX_CONCURRENT_CLASSIFY = 3;

/** What `start()` creates the request from; read when the request is created, not before. */
export interface ReviewRequestInput {
  requestType: number;
  title: string;
  answers: Record<string, unknown>;
}

export interface ReviewEntry {
  /** `working` until the file is uploaded and classified (or failed); then `done` or `failed`. */
  state: 'working' | 'done' | 'failed';
  documentId?: string;
  /** `failed`: the user-facing reason. */
  message?: string;
  /** `done`: the classifier's answer, or null when the call itself failed ("Couldn't classify"). */
  classification?: DocumentClassification | null;
}

const localRowId = (fileId: string): string => `local:${fileId}`;

/** The picker row for one file. Exported for tests. */
export function rowFor(file: Pick<IUploadedFile, 'id' | 'name'>, entry: ReviewEntry | undefined): DocumentSubjectRow {
  // Not yet known (pending, failed, or no answer): reviewable, so the server decides on submit.
  const base = {
    fileName: file.name,
    typeLabel: null,
    confidence: null,
    matchesRequestType: false,
    suggested: false,
    reviewable: true,
  };
  if (!entry || entry.state === 'working') {
    return { ...base, documentId: entry?.documentId ?? localRowId(file.id), status: 'pending', source: 'classifier' };
  }
  if (entry.state === 'failed') {
    return {
      ...base,
      documentId: localRowId(file.id),
      status: 'failed',
      source: 'classifier',
      message: entry.message,
    };
  }
  const documentId = entry.documentId ?? localRowId(file.id);
  const c = entry.classification;
  if (!c) return { ...base, documentId, status: 'unavailable', source: 'classifier' };
  return {
    documentId,
    fileName: file.name,
    status: c.status,
    typeLabel: c.typeLabel,
    confidence: c.confidence,
    matchesRequestType: c.matchesRequestType,
    suggested: c.suggested,
    source: c.source,
    reviewable: c.reviewable,
  };
}

export interface NdaReviewFlow {
  files: IUploadedFile[];
  addFiles: (added: IUploadedFile[]) => void;
  /** Removes a file that has not reached the server (or whose upload failed). A file already on the request stays. */
  removeFile: (fileId: string) => void;
  /** File ids already on the request (uploaded): these cannot be removed here. */
  onRequestIds: ReadonlySet<string>;
  rows: DocumentSubjectRow[];
  selected: string[];
  setSelected: (ids: string[]) => void;
  reasons: Record<string, string>;
  setReason: (documentId: string, reason: string) => void;
  /** The created request's id, or null before the second review step first opens. */
  requestId: string | null;
  /** The answers the request was created with, serialised, to tell the requester when later edits did not reach it. */
  createdWith: string | null;
  start: () => void;
  retry: (documentId: string) => void;
  /** Creating the request failed (or a sign-in is needed): the message, with `start` as "Try again". */
  flowError: string | null;
  /** Every row has settled, and there is at least one. */
  allSettled: boolean;
}

export function useNdaReviewFlow(getRequest: () => ReviewRequestInput): NdaReviewFlow {
  const [files, setFiles] = React.useState<IUploadedFile[]>([]);
  const [entries, setEntries] = React.useState<Record<string, ReviewEntry>>({});
  const [selected, setSelectedState] = React.useState<string[]>([]);
  const [reasons, setReasons] = React.useState<Record<string, string>>({});
  const [requestId, setRequestId] = React.useState<string | null>(null);
  const [createdWith, setCreatedWith] = React.useState<string | null>(null);
  const [flowError, setFlowError] = React.useState<string | null>(null);

  // Latest values for the long-running work below, which must not close over a stale render.
  const filesRef = React.useRef(files);
  filesRef.current = files;
  const getRequestRef = React.useRef(getRequest);
  getRequestRef.current = getRequest;

  const engine = React.useMemo(() => {
    const started = new Set<string>();
    let requestIdValue: string | null = null;
    let creating: Promise<string> | null = null;
    let uploadChain: Promise<void> = Promise.resolve();
    const queue: Array<{ fileId: string; documentId: string }> = [];
    let active = 0;

    const patch = (fileId: string, entry: ReviewEntry): void => setEntries(prev => ({ ...prev, [fileId]: entry }));

    const ensureRequest = (): Promise<string> => {
      if (requestIdValue) return Promise.resolve(requestIdValue);
      if (!creating) {
        const input = getRequestRef.current();
        creating = submitServiceRequest(input)
          .then(created => {
            requestIdValue = created.sprk_servicerequestid;
            setRequestId(requestIdValue);
            setCreatedWith(JSON.stringify({ title: input.title, answers: input.answers }));
            return requestIdValue;
          })
          .finally(() => {
            creating = null;
          });
      }
      return creating;
    };

    const pump = (): void => {
      while (active < MAX_CONCURRENT_CLASSIFY && queue.length > 0) {
        const job = queue.shift()!;
        active += 1;
        void classify(job.fileId, job.documentId).finally(() => {
          active -= 1;
          pump();
        });
      }
    };

    const classify = async (fileId: string, documentId: string): Promise<void> => {
      let classification: DocumentClassification | null = null;
      try {
        classification = await classifyDocument(requestIdValue!, documentId);
      } catch {
        // "Couldn't classify": the row can still be ticked, and the server classifies it again at Submit.
        classification = null;
      }
      patch(fileId, { state: 'done', documentId, classification });
      if (classification) {
        const row = rowFor({ id: fileId, name: '' }, { state: 'done', documentId, classification });
        setSelectedState(prev => applySuggestedSelection(prev, row, MAX_SUBJECT_DOCUMENTS) as string[]);
      }
    };

    const upload = async (fileId: string): Promise<void> => {
      const file = filesRef.current.find(f => f.id === fileId);
      if (!file) return;
      patch(fileId, { state: 'working' });
      try {
        const created = await uploadRequestDocument(requestIdValue!, file.file);
        patch(fileId, { state: 'working', documentId: created.sprk_documentid });
        queue.push({ fileId, documentId: created.sprk_documentid });
        pump();
      } catch (err) {
        started.delete(fileId); // a Retry sends it again
        patch(fileId, { state: 'failed', message: reviewErrorMessage(err) });
      }
    };

    const start = (): void => {
      const toSend = filesRef.current.filter(f => !started.has(f.id)).map(f => f.id);
      if (toSend.length === 0 && requestIdValue) return;
      toSend.forEach(id => started.add(id));
      void ensureRequest().then(
        () => {
          setFlowError(null);
          // One upload at a time, in the order the files were added.
          for (const id of toSend) uploadChain = uploadChain.then(() => upload(id));
        },
        err => {
          toSend.forEach(id => started.delete(id));
          setFlowError(reviewErrorMessage(err));
        }
      );
    };

    return {
      start,
      isStarted: (fileId: string) => started.has(fileId),
      forget: (fileId: string) => started.delete(fileId),
    };
  }, []);

  const addFiles = React.useCallback((added: IUploadedFile[]) => setFiles(prev => [...prev, ...added]), []);

  const onRequestIds = React.useMemo(
    () =>
      new Set(
        Object.entries(entries)
          .filter(([, e]) => e.documentId)
          .map(([id]) => id)
      ),
    [entries]
  );

  const removeFile = React.useCallback(
    (fileId: string) => {
      if (onRequestIds.has(fileId)) return;
      engine.forget(fileId);
      setFiles(prev => prev.filter(f => f.id !== fileId));
      setEntries(prev => {
        const { [fileId]: _gone, ...rest } = prev;
        return rest;
      });
    },
    [engine, onRequestIds]
  );

  const rows = React.useMemo(() => files.map(f => rowFor(f, entries[f.id])), [files, entries]);

  // A tick on a row that disappeared (a retry replaces the row id) is dropped.
  const validSelected = React.useMemo(
    () => selected.filter(id => rows.some(r => r.documentId === id)),
    [selected, rows]
  );

  const retry = React.useCallback(
    (documentId: string) => {
      const file = files.find(f => localRowId(f.id) === documentId);
      if (file) engine.start();
    },
    [engine, files]
  );

  return {
    files,
    addFiles,
    removeFile,
    onRequestIds,
    rows,
    selected: validSelected,
    setSelected: setSelectedState,
    reasons,
    setReason: (documentId, reason) => setReasons(prev => ({ ...prev, [documentId]: reason })),
    requestId,
    createdWith,
    start: engine.start,
    retry,
    flowError,
    allSettled: rows.length > 0 && rows.every(isRowSettled),
  };
}
