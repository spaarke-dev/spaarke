/**
 * refusedEditLabels - the closed map from a refused edit's reason code to the short sentence the intake approval item shows
 * ("Changes to make by hand", spaarke-intake-pipeline-r1 task 015b). The codes are the redline engine's own
 * (`src/accelerators/core/engines/ooxml_redline.py`, `EDIT_REFUSAL_CODES`) plus the BFF's `edit_invalid`. The labels are deliberately
 * short and neutral: they say what could not be done, never why the model was wrong. A code outside the set (a newer server) shows the
 * generic label, never the raw code. No React.
 */

export const REFUSED_EDIT_LABELS: Readonly<Record<string, string>> = {
  para_not_found: 'Clause not found',
  para_not_unique: 'Clause text appears more than once',
  not_found: 'Text not found in the clause',
  not_unique: 'Text appears more than once in the clause',
  in_existing_markup: 'Sits inside an existing tracked change, link or content control',
  word_boundary: 'Starts or ends in the middle of a word',
  old_not_in_find: 'The edit is inconsistent',
  crosses_markup: 'Would cross an existing tracked change, link or content control',
  crosses_field_or_drawing: 'Would cross a field or a picture',
  in_field_result: 'Is a field result that Word recalculates',
  nothing_after_heading: 'The clause has no text after its number and heading',
  edit_invalid: 'The edit could not be applied',
};

/** The label shown for a code the map does not hold. */
export const REFUSED_EDIT_FALLBACK_LABEL = 'Could not be applied';

/** The short sentence for a refused edit's reason code. */
export function refusedEditLabel(code: string | null | undefined): string {
  return code != null && Object.prototype.hasOwnProperty.call(REFUSED_EDIT_LABELS, code)
    ? REFUSED_EDIT_LABELS[code]
    : REFUSED_EDIT_FALLBACK_LABEL;
}
