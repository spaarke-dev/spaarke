/**
 * Access-check notices for search results (#3528).
 *
 * The server withholds a row the caller cannot be shown, and it says when it could not check:
 *   - `ACCESS_CHECK_UNAVAILABLE` (in `metadata.warnings`): the check of which rows the caller may open could not run
 *     (Dataverse unreachable, a timeout, no verified caller), so rows were withheld. An empty page then means "not
 *     checked", not "no match".
 *   - `PARTIAL_RESULTS`: some rows were withheld.
 *   - A 503 whose ProblemDetails `code` is `ACCESS_CHECK_UNAVAILABLE`: a record-scoped or document-list search whose
 *     check could not run (it replaces a 403 that wrongly said the caller lacked access).
 *
 * The page never shows "no results" or a permission error for these, and never names a timeout as the reason.
 * Warnings are read defensively: the field may be absent (record search gains it separately), and an entry may be a
 * plain code string or an object with a `code`.
 */

import { isApiError, problemOf } from '@spaarke/auth';

export const ACCESS_CHECK_UNAVAILABLE_CODE = 'ACCESS_CHECK_UNAVAILABLE';
export const PARTIAL_RESULTS_CODE = 'PARTIAL_RESULTS';

/**
 * - `unavailable`: nothing is shown and the check did not run; the page says so and offers a retry.
 * - `partial`: results are shown, but some may be withheld; a banner above them says so.
 */
export type AccessNotice = 'unavailable' | 'partial';

/** What the notice calls the rows the search returns. */
export type AccessNoticeNoun = 'documents' | 'records';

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
 *   - ACCESS_CHECK_UNAVAILABLE or PARTIAL_RESULTS, rows shown -> `partial`
 *   - PARTIAL_RESULTS with nothing shown, or neither code -> null (the page is unchanged)
 */
export function accessNoticeOf(codes: Iterable<string>, resultCount: number): AccessNotice | null {
  const set = new Set(codes);
  if (set.has(ACCESS_CHECK_UNAVAILABLE_CODE)) return resultCount > 0 ? 'partial' : 'unavailable';
  if (set.has(PARTIAL_RESULTS_CODE) && resultCount > 0) return 'partial';
  return null;
}

/** True when a thrown error is the server saying the access check could not run (HTTP 503 `ACCESS_CHECK_UNAVAILABLE`). */
export function isAccessCheckUnavailable(err: unknown): boolean {
  return isApiError(err) && problemOf(err)?.code === ACCESS_CHECK_UNAVAILABLE_CODE;
}

/** The text of an empty page whose access check did not run. */
export function accessUnavailableMessage(noun: AccessNoticeNoun): string {
  return `We couldn't confirm which ${noun} you can open right now. Try again in a moment.`;
}

/** The text of the banner above results when some may be withheld. */
export const ACCESS_PARTIAL_MESSAGE =
  "Some results may be missing because we couldn't confirm your access to them. Try again in a moment.";
