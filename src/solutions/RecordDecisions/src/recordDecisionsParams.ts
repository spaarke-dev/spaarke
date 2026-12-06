/**
 * The Record Decisions page's launch parameters (spaarke-intake-pipeline-r1 task 018, FR-11).
 *
 * The ribbon (`Spaarke.RecordDecisions.open` in `sprk_recorddecisions_launcher.js`) opens this page with the dialog data
 * `entity=<logical name>&id=<record id>`. `readRecordDecisionsParams` takes the already-parsed data (`parseDataParams()`) and returns the
 * validated record, or `null` when either value is missing or malformed: the page then shows its error bar and reads nothing.
 *
 * Validation is the shared `normalizeRecordRef` (the one logical-name / GUID check the other record pages use). It is a courtesy (no
 * read is built from junk); the server is the authority: the worklist answers only what the caller may read, and the page only ever
 * filters that answer to this record. A contract test (`recordDecisionsPage.test.tsx` in `Spaarke.UI.Components`) runs the exact string
 * the launcher builds through this function, so renaming a key on either side fails it.
 *
 * Nothing here names a table: any logical name is accepted (the panel is context-agnostic).
 */
import { normalizeRecordRef } from '@spaarke/ui-components/utils/guid';

export interface IRecordDecisionsParams {
  /** The record's table logical name (lower case). */
  recordType: string;
  /** The record's id, without braces, lower case. */
  recordId: string;
}

export function readRecordDecisionsParams(
  params: Readonly<Record<string, string | undefined>>
): IRecordDecisionsParams | null {
  const ref = normalizeRecordRef(params.entity, params.id);
  return ref ? { recordType: ref.entityType, recordId: ref.id } : null;
}
