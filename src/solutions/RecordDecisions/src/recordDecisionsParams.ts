/**
 * The Record Decisions page's launch parameters (spaarke-intake-pipeline-r1 task 018, FR-11).
 *
 * The ribbon (`Spaarke.RecordDecisions.open` in `sprk_recorddecisions_launcher.js`) opens this page with the dialog data
 * `entity=<logical name>&id=<record id>`. `readRecordDecisionsParams` takes the already-parsed data (`parseDataParams()`) and returns the
 * validated record, or `null` when either value is missing or malformed: the page then shows its error bar and reads nothing.
 *
 * Validation is a courtesy (no read is built from junk). The server is the authority: the worklist answers only what the caller may read,
 * and the page only ever filters that answer to this record. A contract test (`recordDecisionsPage.test.tsx` in `Spaarke.UI.Components`)
 * runs the exact string the launcher builds through this function, so renaming a key on either side fails it.
 *
 * Nothing here names a table: any logical name is accepted (the panel is context-agnostic).
 */

/** A Dataverse table logical name: lower-case letters, digits and underscores, not starting with a digit. */
const LOGICAL_NAME = /^[a-z_][a-z0-9_]*$/;

/** A GUID, with or without braces (the form API returns it braced). */
const GUID_BODY = '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}';
const GUID = new RegExp(`^(?:${GUID_BODY}|\\{${GUID_BODY}\\})$`);

export interface IRecordDecisionsParams {
  /** The record's table logical name. */
  recordType: string;
  /** The record's id as given (the panel normalises braces and case when it matches). */
  recordId: string;
}

export function readRecordDecisionsParams(
  params: Readonly<Record<string, string | undefined>>
): IRecordDecisionsParams | null {
  const recordType = params.entity ?? '';
  const recordId = params.id ?? '';
  if (!LOGICAL_NAME.test(recordType) || !GUID.test(recordId)) return null;
  return { recordType, recordId };
}
