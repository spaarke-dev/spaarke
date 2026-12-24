/**
 * Open a version's document (ebilling-r1 task 196, owner choice B1; copied from InvoiceFiles `services/fileActions.ts` Open). The bytes come
 * only from the content route (`GET /api/finance/files/{fileId}/content`, task 090) through `authenticatedFetch` (a bearer token cannot
 * ride a plain link), then open in a new tab as a blob URL. The content route's parent-Read check and its uniform refusal decide who may
 * see the file; the page adds nothing (uac-r2 condition 2).
 *
 * The tab is opened BEFORE the fetch (still inside the click, so a pop-up blocker allows it) and pointed at the blob afterwards; a failed
 * fetch closes the tab and returns the reason. The browser pieces are injected so the logic is tested without a DOM.
 */

import { RATE_TEMPLATE_FILE_NAME, type ApiFailure, type ApiResult, type ProcedureApi } from './procedureApi';

export interface TabLike {
  close(): void;
  navigate(url: string): void;
}

export interface FileActionDeps {
  api: Pick<ProcedureApi, 'fetchFile'>;
  /** Open an empty tab (called synchronously on click); null when the browser refused. */
  openTab: () => TabLike | null;
  createObjectUrl: (blob: Blob) => string;
  revokeObjectUrl: (url: string) => void;
  later: (fn: () => void, ms: number) => void;
  /** Save a blob URL to the user's downloads under `fileName`. */
  saveUrl: (url: string, fileName: string) => void;
}

export type ActionResult = { ok: true } | { ok: false; message: string };

export const REVOKE_AFTER_MS = 60_000;

/** The sentence for a failed open (uac-r2 condition 6: a 403 and a 404 read the same). */
export function fileFailureMessage(f: ApiFailure): string {
  if (f.signInFailed) return 'Sign-in could not be verified for this session. Retry, or reload the page.';
  if (f.status === 409) return 'This file is still being scanned for malware. Try again in a few minutes.';
  if (f.errorCode === 'ebilling.disabled') return 'eBilling is not enabled in this environment.';
  if (f.status === 403 || f.status === 404) return 'This file is not available.';
  if (f.status === 503) return 'The file store is unavailable. Try again later.';
  return 'The file could not be opened. Try again in a moment.';
}

export async function openVersionFile(fileId: string, deps: FileActionDeps): Promise<ActionResult> {
  // Synchronously, before the first await: inside the click, so a pop-up blocker allows the tab.
  const tab = deps.openTab();
  if (!tab) return { ok: false, message: 'Your browser blocked the new tab. Allow pop-ups for this site and try again.' };

  const result = await deps.api.fetchFile(fileId);
  if (!result.ok) {
    tab.close();
    return { ok: false, message: fileFailureMessage(result.failure) };
  }

  const url = deps.createObjectUrl(result.value.blob);
  tab.navigate(url);
  deps.later(() => deps.revokeObjectUrl(url), REVOKE_AFTER_MS);
  return { ok: true };
}

/**
 * Downloads the rate workbook template (#4465). The bytes come through `authenticatedFetch` (a bearer token cannot ride a plain link), then
 * are saved from a blob URL.
 */
export async function downloadRateTemplate(
  api: Pick<ProcedureApi, 'rateCardTemplate'>,
  deps: Pick<FileActionDeps, 'createObjectUrl' | 'revokeObjectUrl' | 'later' | 'saveUrl'>
): Promise<ApiResult<void>> {
  const result = await api.rateCardTemplate();
  if (!result.ok) return result;
  const url = deps.createObjectUrl(result.value.blob);
  deps.saveUrl(url, RATE_TEMPLATE_FILE_NAME);
  deps.later(() => deps.revokeObjectUrl(url), REVOKE_AFTER_MS);
  return { ok: true, value: undefined };
}

/** The browser wiring used by the page (not by the tests). */
export function browserFileDeps(api: Pick<ProcedureApi, 'fetchFile'>): FileActionDeps {
  return {
    api,
    openTab: () => {
      const tab = window.open('', '_blank');
      if (!tab) return null;
      try {
        tab.opener = null;
        // eslint-disable-next-line no-restricted-syntax -- deliberate, as InvoiceFiles: some hosts refuse the assignment; nothing to surface.
      } catch {
        // Some hosts refuse the assignment; the blob is same-origin content either way.
      }
      return { close: () => tab.close(), navigate: url => { tab.location.href = url; } };
    },
    createObjectUrl: blob => URL.createObjectURL(blob),
    revokeObjectUrl: url => URL.revokeObjectURL(url),
    later: (fn, ms) => {
      window.setTimeout(fn, ms);
    },
    saveUrl: (url, fileName) => {
      const link = document.createElement('a');
      link.href = url;
      link.download = fileName;
      document.body.appendChild(link);
      link.click();
      link.remove();
    },
  };
}
