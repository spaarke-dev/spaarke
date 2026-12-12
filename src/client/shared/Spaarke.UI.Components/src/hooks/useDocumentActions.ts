/**
 * useDocumentActions — Document-specific action handlers for command bar
 *
 * Actions:
 *   1. Open in Web: GET /api/documents/{id}/open-links → open webUrl
 *   2. Open in Desktop: GET /api/documents/{id}/open-links → open desktopUrl in the Office app;
 *      no desktopUrl (not an Office file) → download through /content (utils/openInDesktopApp.ts)
 *   3. Download: GET /api/documents/{id}/download → browser download
 *   4. Delete: confirm → DELETE /api/documents/{id}
 *   5. Email a Link: GET open-links → compose mailto:
 *   6. Send to Index: POST /api/ai/rag/send-to-index (index only: it queues no Document Profile run)
 *
 * Originally lived in `src/client/code-pages/SemanticSearch/src/hooks/useDocumentActions.ts`.
 * Moved verbatim into a shared document-operations package by task 031 (spaarkeai-compose-r1)
 * so SemanticSearch and Compose share a single source of truth for document operations.
 * reuse-governance-tightening-r1 task 033 moved it unchanged into @spaarke/ui-components
 * (owner decision, notes/package-reviews.md §6). It is exported from the main barrel only,
 * not from pcf-safe.ts: no PCF control calls it.
 *
 * Smallest-possible-change pivot: the hook now accepts a `bffBaseUrl`
 * parameter rather than importing SemanticSearch's local
 * `services/apiBase.getBffBaseUrl`. This decouples the hook from
 * SemanticSearch internals without altering any of the six actions'
 * fetch shapes, payloads, error semantics, or return contract.
 *
 * @see ADR-013: All document operations go through BFF API
 * @see FileAccessEndpoints.cs — open-links endpoint
 * @see DocumentOperationsEndpoints.cs — delete endpoint
 * @see RagEndpoints.cs — send-to-index endpoint (per-document Write check, per-document results)
 */

import { useState, useCallback } from 'react';
import { authenticatedFetch, isApiError, isAuthFailure, problemOf } from '@spaarke/auth';
import { openInDesktopApp, saveBlobAsFile } from '../utils/openInDesktopApp';
import { cleanGuid } from '../utils/guid';

// =============================================
// Types
// =============================================

interface OpenLinksResponse {
  webUrl: string;
  desktopUrl?: string;
  mimeType: string;
  fileName: string;
}

export interface UseDocumentActionsOptions {
  /**
   * Resolved BFF base URL (host only, e.g. `https://host.azurewebsites.net`).
   * Callers supply this from their own runtime-config plumbing (e.g.
   * `getBffBaseUrl()` cached after `resolveRuntimeConfig()`).
   */
  bffBaseUrl: string;
  /**
   * Resolves the Azure AD tenant id Send to Index posts as `TenantId` (the BFF compares it with the caller's
   * token and refuses a mismatch). Callers supply it from their resolved runtime config — e.g. `resolveTenantIdSync`
   * from `@spaarke/auth` — and it runs at click time. Only `sendToIndex` uses it; a caller that never sends to the
   * index can leave it out. An empty result stops the send with a message.
   */
  getTenantId?: () => string | null | undefined;
}

/** One document's outcome in the send-to-index response (RagEndpoints.cs `SendToIndexDocumentResult`). */
interface SendToIndexDocumentResult {
  documentId?: string;
  success?: boolean;
  chunksIndexed?: number;
  errorMessage?: string | null;
}

interface SendToIndexResponse {
  results?: SendToIndexDocumentResult[] | null;
}

export interface UseDocumentActionsResult {
  openInWeb: (documentId: string) => Promise<void>;
  openInDesktop: (documentId: string) => Promise<void>;
  download: (documentId: string) => Promise<void>;
  deleteDocuments: (documentIds: string[], onSuccess: () => void) => Promise<void>;
  emailLink: (documentId: string) => Promise<void>;
  sendToIndex: (documentIds: string[]) => Promise<void>;
  isActing: boolean;
  /**
   * The last failed action as a sentence a user can read — "Couldn't delete the document: <reason>" — or
   * null. Consumers show it in their own notification surface; it clears when the next action starts.
   */
  actionError: string | null;
}

// =============================================
// Failure text
// =============================================

/** The sentence for an HTTP failure the server did not explain (no ProblemDetails `detail`). */
function statusSentence(status: number): string | null {
  if (status === 401) return 'Your sign-in has expired. Refresh the page to sign in again.';
  if (status === 403) return 'You do not have permission to do this with this document.';
  if (status === 404) return 'The document was not found.';
  if (status === 409) return 'The document was changed at the same time by someone else. Refresh and try again.';
  if (status === 429) return 'Too many requests. Wait a moment and try again.';
  if (status >= 500) return 'The document service is temporarily unavailable. Try again in a few minutes.';
  return null;
}

/**
 * Why an action failed, for a user. `authenticatedFetch` never returns a non-2xx Response: it throws
 * `ApiError` (status + ProblemDetails) or, once its 401 retries are spent, `AuthError`. So the reason is
 * the server's `detail`, else a sentence for the status, else its `title` — never the bare ApiError
 * message ("HTTP 500") or the browser's "Failed to fetch".
 */
function failureReason(err: unknown): string {
  if (isApiError(err)) {
    const problem = problemOf(err);
    const detail = typeof problem?.detail === 'string' ? problem.detail.trim() : '';
    const title = typeof problem?.title === 'string' ? problem.title.trim() : '';
    return detail || statusSentence(err.status) || title || `The request failed (HTTP ${err.status}).`;
  }
  if (isAuthFailure(err)) return 'Your sign-in has expired. Refresh the page to sign in again.';
  if (err instanceof TypeError) return 'The Spaarke server could not be reached. Check your connection.';
  return 'Something went wrong. Try again.';
}

/** "<frame>: <reason>" — e.g. "Couldn't delete the document: The document was not found." */
function failureMessage(frame: string, err: unknown): string {
  return `${frame}: ${failureReason(err)}`;
}

/** "the document" / "2 documents" for the action frames. */
function documentsPhrase(count: number): string {
  return count === 1 ? 'the document' : `${count} documents`;
}

// =============================================
// Helpers
// =============================================

async function getDocumentLinks(bffBaseUrl: string, documentId: string): Promise<OpenLinksResponse> {
  const response = await authenticatedFetch(`${bffBaseUrl}/api/documents/${documentId}/open-links`);
  return response.json() as Promise<OpenLinksResponse>;
}

async function deleteDocument(bffBaseUrl: string, documentId: string): Promise<void> {
  await authenticatedFetch(`${bffBaseUrl}/api/documents/${documentId}`, { method: 'DELETE' });
}

/**
 * One POST for all the ids. `authenticatedFetch` throws on a non-2xx (a 403 when the caller may write none of
 * the documents), so a returned body is a 200 whose per-document results say what was indexed.
 */
async function postSendToIndex(
  bffBaseUrl: string,
  documentIds: string[],
  tenantId: string
): Promise<SendToIndexResponse> {
  const response = await authenticatedFetch(`${bffBaseUrl}/api/ai/rag/send-to-index`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    // ADR-044: canonicalize to bare-lowercase before the ids cross the boundary.
    body: JSON.stringify({ DocumentIds: documentIds.map(cleanGuid), TenantId: tenantId }),
  });
  return (await response.json()) as SendToIndexResponse;
}

/**
 * The sentence for a 200 that did not index everything, or null when every document was indexed.
 * indexing-pipeline.md: Success = false and ChunksIndexed = 0 are both failures — a document that produced no
 * chunks is not searchable. A requested document the response does not mention counts as not indexed.
 */
function notIndexedMessage(requestedCount: number, response: SendToIndexResponse): string | null {
  const results = Array.isArray(response.results) ? response.results : [];
  const failed = results.filter(r => !r.success || !((r.chunksIndexed ?? 0) > 0));
  const unreported = Math.max(0, requestedCount - results.length);
  const notIndexed = failed.length + unreported;
  if (notIndexed === 0) return null;

  const reason =
    failed.map(r => (typeof r.errorMessage === 'string' ? r.errorMessage.trim() : '')).find(m => m.length > 0) ??
    (failed.length > 0 ? 'No searchable content was produced.' : 'The server did not report a result.');
  const subject =
    notIndexed === requestedCount
      ? requestedCount === 1
        ? 'The document was'
        : `All ${requestedCount} documents were`
      : `${notIndexed} of ${requestedCount} documents were`;
  return `${subject} not indexed: ${reason}`;
}

// =============================================
// Hook
// =============================================

export function useDocumentActions(options: UseDocumentActionsOptions): UseDocumentActionsResult {
  const { bffBaseUrl, getTenantId } = options;
  const [isActing, setIsActing] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);

  const openInWeb = useCallback(
    async (documentId: string) => {
      setIsActing(true);
      setActionError(null);
      try {
        const links = await getDocumentLinks(bffBaseUrl, documentId);
        window.open(links.webUrl, '_blank');
      } catch (err) {
        setActionError(failureMessage("Couldn't open the document", err));
      } finally {
        setIsActing(false);
      }
    },
    [bffBaseUrl]
  );

  const openInDesktop = useCallback(
    async (documentId: string) => {
      setIsActing(true);
      setActionError(null);
      try {
        const links = await getDocumentLinks(bffBaseUrl, documentId);
        // Office files open in the Office app; anything else downloads (ISS-004, utils/openInDesktopApp.ts).
        await openInDesktopApp({ bffBaseUrl, documentId, links, fetch: authenticatedFetch });
      } catch (err) {
        setActionError(failureMessage("Couldn't open the document in the desktop app", err));
      } finally {
        setIsActing(false);
      }
    },
    [bffBaseUrl]
  );

  const download = useCallback(
    async (documentId: string) => {
      setIsActing(true);
      setActionError(null);
      try {
        const url = `${bffBaseUrl}/api/documents/${documentId}/download`;
        const response = await authenticatedFetch(url);
        const blob = await response.blob();
        // Extract filename from Content-Disposition or use fallback
        const disposition = response.headers.get('Content-Disposition');
        const match = disposition?.match(/filename\*?=(?:UTF-8'')?["']?([^"';\n]+)/i);
        saveBlobAsFile(blob, match?.[1] ?? `document-${documentId}`);
      } catch (err) {
        setActionError(failureMessage("Couldn't download the document", err));
      } finally {
        setIsActing(false);
      }
    },
    [bffBaseUrl]
  );

  const deleteDocuments = useCallback(
    async (documentIds: string[], onSuccess: () => void) => {
      const count = documentIds.length;
      const confirmed = window.confirm(
        `Are you sure you want to delete ${count} document${count !== 1 ? 's' : ''}? This action cannot be undone.`
      );
      if (!confirmed) return;

      setIsActing(true);
      setActionError(null);
      try {
        await Promise.all(documentIds.map(id => deleteDocument(bffBaseUrl, id)));
        onSuccess();
      } catch (err) {
        setActionError(failureMessage(`Couldn't delete ${documentsPhrase(count)}`, err));
      } finally {
        setIsActing(false);
      }
    },
    [bffBaseUrl]
  );

  const emailLink = useCallback(
    async (documentId: string) => {
      setIsActing(true);
      setActionError(null);
      try {
        const links = await getDocumentLinks(bffBaseUrl, documentId);
        const subject = encodeURIComponent(`Document: ${links.fileName}`);
        const body = encodeURIComponent(`View this document:\n${links.webUrl}`);
        window.location.href = `mailto:?subject=${subject}&body=${body}`;
      } catch (err) {
        setActionError(failureMessage("Couldn't create the email link", err));
      } finally {
        setIsActing(false);
      }
    },
    [bffBaseUrl]
  );

  const sendToIndex = useCallback(
    async (documentIds: string[]) => {
      if (documentIds.length === 0) return;
      setIsActing(true);
      setActionError(null);
      try {
        const tenantId = getTenantId?.();
        if (!tenantId) {
          setActionError(
            `Couldn't send ${documentsPhrase(documentIds.length)} to the index: Could not determine your tenant. Refresh the page and try again.`
          );
          return;
        }
        const response = await postSendToIndex(bffBaseUrl, documentIds, tenantId);
        setActionError(notIndexedMessage(documentIds.length, response));
      } catch (err) {
        setActionError(failureMessage(`Couldn't send ${documentsPhrase(documentIds.length)} to the index`, err));
      } finally {
        setIsActing(false);
      }
    },
    [bffBaseUrl, getTenantId]
  );

  return {
    openInWeb,
    openInDesktop,
    download,
    deleteDocuments,
    emailLink,
    sendToIndex,
    isActing,
    actionError,
  };
}
