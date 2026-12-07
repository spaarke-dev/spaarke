/**
 * Access-check notices for search results (#3528).
 *
 * The search server withholds a row the caller cannot be shown, and says when it could not check:
 *   - `ACCESS_CHECK_UNAVAILABLE`: the check of which documents the caller may open could not run, so rows were
 *     withheld. An empty list then means "not checked", not "no match".
 *   - `PARTIAL_RESULTS`: some rows were withheld.
 *
 * The widget never shows "No results found" for the first, and never names a timeout as the reason. Warnings are read
 * defensively: the field may be absent, and an entry may be a plain code string or an object with a `code`.
 *
 * Kept local to this widget, like the same helper in the SemanticSearch code page and the SemanticSearchControl PCF: a
 * shared copy would have to ship through `@spaarke/ui-components`' `dist` build (this package type-checks against it),
 * which is not worth it for about twenty lines of pure logic.
 */

export const ACCESS_CHECK_UNAVAILABLE_CODE = 'ACCESS_CHECK_UNAVAILABLE';
export const PARTIAL_RESULTS_CODE = 'PARTIAL_RESULTS';

/** A warning as the search returns it in `metadata.warnings`: an object with a `code`, or the bare code. */
export type SearchWarningInput = string | { code: string; message?: string };

/**
 * - `unavailable`: nothing is shown and the check did not run; the widget says so (and offers a retry when the host
 *   supplies one).
 * - `partial`: results are shown, but some may be withheld; a banner above them says so.
 */
export type SearchAccessNotice = 'unavailable' | 'partial';

/** The text of an empty list whose access check did not run. */
export const ACCESS_UNAVAILABLE_MESSAGE =
  "We couldn't confirm which documents you can open right now. Try again in a moment.";

/** The text of the banner above results when some may be withheld. */
export const ACCESS_PARTIAL_MESSAGE =
  "Some results may be missing because we couldn't confirm your access to them. Try again in a moment.";

/** The warning codes in a `warnings` value, whatever shape it has. */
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
 * The notice for a set of warnings and the number of rows shown.
 *   - ACCESS_CHECK_UNAVAILABLE, nothing shown -> `unavailable`
 *   - ACCESS_CHECK_UNAVAILABLE or PARTIAL_RESULTS, rows shown -> `partial`
 *   - PARTIAL_RESULTS with nothing shown, or neither code -> null (the widget is unchanged)
 */
export function searchAccessNoticeOf(warnings: unknown, resultCount: number): SearchAccessNotice | null {
  const codes = new Set(warningCodesOf(warnings));
  if (codes.has(ACCESS_CHECK_UNAVAILABLE_CODE)) return resultCount > 0 ? 'partial' : 'unavailable';
  if (codes.has(PARTIAL_RESULTS_CODE) && resultCount > 0) return 'partial';
  return null;
}
