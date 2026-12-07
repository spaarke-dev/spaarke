/**
 * Access-check notices for search results (#3528).
 *
 * The server withholds a row the caller cannot be shown, and says when it could not check:
 *   - `ACCESS_CHECK_UNAVAILABLE` (in `metadata.warnings`): the check of which documents the caller may open could not
 *     run, so rows were withheld. An empty page then means "not checked", not "no match".
 *   - `PARTIAL_RESULTS`: some rows were withheld because the caller lacks access to their parent records or the check
 *     budget was reached. A retry will not help, so unlike the first it never says to try again.
 *   - A 503 whose ProblemDetails `code` is `ACCESS_CHECK_UNAVAILABLE`: a record-scoped or document-list search whose
 *     check could not run (it replaces a 403 that wrongly said the caller lacked access). The API service turns it
 *     into a SearchError carrying that code.
 *
 * The control never shows "no results" or a permission error for these, and never names a timeout as the reason.
 *
 * Kept local to this control, like the same helper in the SemanticSearch code page and the Console widget: a shared copy
 * would have to ship through the shared library's `dist` build (this control and the widget package both type-check
 * against it), which is not worth it for about twenty lines of pure logic.
 */

import type { SearchError } from '../types';

export const ACCESS_CHECK_UNAVAILABLE_CODE = 'ACCESS_CHECK_UNAVAILABLE';
export const PARTIAL_RESULTS_CODE = 'PARTIAL_RESULTS';

/**
 * - `unavailable`: nothing is shown and the check did not run; the control says so and offers a retry.
 * - `partial`: results are shown, but a check did not run (ACCESS_CHECK_UNAVAILABLE), so some may be missing; a warning
 *   banner above them says so and to try again.
 * - `withheld`: results are shown and some were withheld by access (PARTIAL_RESULTS alone); an info banner says so.
 *   No retry: the withheld rows stay withheld.
 */
export type AccessNotice = 'unavailable' | 'partial' | 'withheld';

/** The text of an empty page whose access check did not run. */
export const ACCESS_UNAVAILABLE_MESSAGE =
  "We couldn't confirm which documents you can open right now. Try again in a moment.";

/** The text of the warning banner above results when a check did not run (ACCESS_CHECK_UNAVAILABLE). */
export const ACCESS_PARTIAL_MESSAGE =
  "Some results may be missing because we couldn't confirm your access to them. Try again in a moment.";

/** The text of the info banner above results when some were withheld by access (PARTIAL_RESULTS alone). */
export const ACCESS_WITHHELD_MESSAGE =
  'Some results may not be shown. Search within a specific record for a complete list.';

/** The warning codes in a response's `metadata.warnings`, whatever shape it has. */
export function warningCodesOf(warnings: unknown): string[] {
  if (!Array.isArray(warnings)) return [];
  const codes: string[] = [];
  for (const w of warnings) {
    if (typeof w === 'string') codes.push(w);
    else if (w && typeof w === 'object' && typeof (w as { code?: unknown }).code === 'string') {
      codes.push((w as { code: string }).code);
    }
  }
  return codes;
}

/**
 * The notice for a set of warning codes and the number of rows shown.
 *   - ACCESS_CHECK_UNAVAILABLE, nothing shown -> `unavailable`
 *   - ACCESS_CHECK_UNAVAILABLE (with or without PARTIAL_RESULTS), rows shown -> `partial`
 *   - PARTIAL_RESULTS alone, rows shown -> `withheld`
 *   - PARTIAL_RESULTS alone with nothing shown, or neither code -> null (the control is unchanged)
 */
export function accessNoticeOf(codes: Iterable<string>, resultCount: number): AccessNotice | null {
  const set = new Set(codes);
  if (set.has(ACCESS_CHECK_UNAVAILABLE_CODE)) return resultCount > 0 ? 'partial' : 'unavailable';
  if (set.has(PARTIAL_RESULTS_CODE) && resultCount > 0) return 'withheld';
  return null;
}

const NOTICE_RANK: Record<AccessNotice, number> = { withheld: 1, partial: 2, unavailable: 3 };

/**
 * The notice after a further page: one already shown stays unless the page reports something stronger (a withheld row
 * becomes `partial` when a later page's check did not run), so the notice never weakens as the user scrolls.
 */
export function mergeAccessNotice(prev: AccessNotice | null, next: AccessNotice | null): AccessNotice | null {
  if (!prev) return next;
  if (!next) return prev;
  return NOTICE_RANK[next] > NOTICE_RANK[prev] ? next : prev;
}

/** True when a search failed because the server could not run the access check (HTTP 503 `ACCESS_CHECK_UNAVAILABLE`). */
export function isAccessCheckUnavailable(err: unknown): boolean {
  return (err as SearchError | null)?.code === ACCESS_CHECK_UNAVAILABLE_CODE;
}
