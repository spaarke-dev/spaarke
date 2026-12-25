/**
 * The record-create draft as the widget reads it (spaarkeai-mcp-bff-api-r3 task 029, FR-04).
 *
 *  - `parseOpening`: the `structuredContent` of `spaarke_create_record` that opened the widget, `{ draftId }` (task 024).
 *  - `parseDraft`: the `structuredContent` of the app-only `spaarke_get_record_draft`, `{ draftId, recordType, hints, files[{ fileId,
 *    name, contentType, sizeBytes }], preFill{ stage, reasonCode?, fields? }?, expiresAt }` (task 024, GetRecordDraftTool.DraftBody).
 *  - `hintFormValues` / `prefillAnswer`: the draft's field-set keys (`title`, `description`, `type`, `practiceArea`) mapped onto the
 *    wizard's own form keys. The pre-fill answer is the JSON the Console's pre-fill endpoint returns (`matterName`, `summary`,
 *    `matterTypeName`, `practiceAreaName`; project: `projectName`, `description`, `projectTypeName`, `practiceAreaName`), so the wizard's
 *    own merge decides hints against AI values (FR-04e).
 *
 * Every id is a bare lowercase GUID (ADR-044, `cleanGuid`). Pure: no I/O.
 */
import { cleanGuid } from '@spaarke/ui-components/utils/guid';

export type RecordType = 'matter' | 'project';

/** The pre-fill stages `spaarke_get_record_draft` reports (GetRecordDraftTool.StageText). */
export type PrefillStage = 'queued' | 'reading' | 'extracting' | 'done' | 'nothing_found' | 'not_configured' | 'failed';

/** Stages after which the draft never changes again: polling stops on each. */
export const TERMINAL_STAGES: ReadonlySet<PrefillStage> = new Set<PrefillStage>([
  'done',
  'nothing_found',
  'not_configured',
  'failed',
]);

const STAGES: ReadonlySet<string> = new Set([
  'queued',
  'reading',
  'extracting',
  'done',
  'nothing_found',
  'not_configured',
  'failed',
]);

export interface DraftFile {
  fileId: string;
  name: string;
  contentType: string;
  sizeBytes: number;
}

export interface DraftPrefill {
  stage: PrefillStage;
  reasonCode: string | null;
  /** The extracted values by field-set key (display names), once there are any. */
  fields: Readonly<Record<string, string>>;
}

export interface RecordDraft {
  draftId: string;
  recordType: RecordType;
  hints: Readonly<Record<string, string>>;
  files: readonly DraftFile[];
  preFill: DraftPrefill | null;
}

/** The Dataverse table each record type is created in (the child-records route's `{table}`). */
export const TABLE_OF: Readonly<Record<RecordType, string>> = { matter: 'sprk_matter', project: 'sprk_project' };

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/** `cleanGuid`, or null when the value is not a GUID (an id that is not a GUID cannot name a draft or a file). */
function guidOrNull(value: unknown): string | null {
  if (typeof value !== 'string') return null;
  const id = cleanGuid(value);
  return /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/.test(id) ? id : null;
}

function stringMap(value: unknown): Record<string, string> {
  if (!isRecord(value)) return {};
  const out: Record<string, string> = {};
  for (const [key, v] of Object.entries(value)) {
    if (typeof v === 'string' && v.trim() !== '') out[key] = v;
  }
  return out;
}

/** The draft id of the result that opened the widget, or null when it carries none. */
export function parseOpening(structured: unknown): string | null {
  return isRecord(structured) ? guidOrNull(structured.draftId) : null;
}

/** The draft as `spaarke_get_record_draft` answered it, or null when the answer is not a readable draft. */
export function parseDraft(structured: unknown): RecordDraft | null {
  if (!isRecord(structured)) return null;
  const draftId = guidOrNull(structured.draftId);
  const recordType = structured.recordType;
  if (!draftId || (recordType !== 'matter' && recordType !== 'project')) return null;

  const files: DraftFile[] = [];
  if (Array.isArray(structured.files)) {
    for (const f of structured.files) {
      if (!isRecord(f)) continue;
      const fileId = guidOrNull(f.fileId);
      if (!fileId || typeof f.name !== 'string') continue;
      files.push({
        fileId,
        name: f.name,
        contentType: typeof f.contentType === 'string' ? f.contentType : '',
        sizeBytes: typeof f.sizeBytes === 'number' && Number.isFinite(f.sizeBytes) ? f.sizeBytes : 0,
      });
    }
  }

  return { draftId, recordType, hints: stringMap(structured.hints), files, preFill: parsePrefill(structured.preFill) };
}

/** The pre-fill part of a draft; an unknown stage reads as failed (the server's own fallback spelling). */
export function parsePrefill(value: unknown): DraftPrefill | null {
  if (!isRecord(value)) return null;
  const stage = typeof value.stage === 'string' && STAGES.has(value.stage) ? (value.stage as PrefillStage) : 'failed';
  return {
    stage,
    reasonCode: typeof value.reasonCode === 'string' ? value.reasonCode : null,
    fields: stringMap(value.fields),
  };
}

/** The wizard's form keys for the draft's field-set keys, per record type (text fields and lookup display names). */
const FORM_KEYS: Readonly<Record<RecordType, Readonly<Record<string, string>>>> = {
  matter: { title: 'matterName', description: 'summary', type: 'matterTypeName', practiceArea: 'practiceAreaName' },
  project: { title: 'projectName', description: 'description', type: 'projectTypeName', practiceArea: 'practiceAreaName' },
};

/**
 * The pre-fill route's JSON answer for the wizard: the pre-fill values under the wizard's keys (no value, no key). Keys the wizard
 * does not know (for example a value the job extracted for Assigned To, which neither form has) are left out.
 */
export function prefillAnswer(recordType: RecordType, fields: Readonly<Record<string, string>>): Record<string, string> {
  const keys = FORM_KEYS[recordType];
  const out: Record<string, string> = {};
  for (const [key, value] of Object.entries(fields)) {
    const formKey = keys[key];
    if (formKey && value.trim() !== '') out[formKey] = value;
  }
  return out;
}

/** A lookup the widget resolved from a hint: the row's id and display name. */
export interface ResolvedLookup {
  id: string;
  name: string;
}

/**
 * The wizard's `initialFormValues` from the hints: the title and description as text; type and practice area only when the widget
 * resolved them to a row (a lookup holds an id, so an unresolved name is left out and the field starts empty). Assigned To has no
 * field in either wizard form, so its hint is not seeded.
 */
export function hintFormValues(
  recordType: RecordType,
  hints: Readonly<Record<string, string>>,
  resolved: { type?: ResolvedLookup | null; practiceArea?: ResolvedLookup | null }
): Record<string, string> {
  const values: Record<string, string> = {};
  if (recordType === 'matter') {
    if (hints.title) values.matterName = hints.title;
    if (hints.description) values.summary = hints.description;
    if (resolved.type) {
      values.matterTypeId = cleanGuid(resolved.type.id);
      values.matterTypeName = resolved.type.name;
    }
  } else {
    if (hints.title) values.projectName = hints.title;
    if (hints.description) values.description = hints.description;
    if (resolved.type) {
      values.projectTypeId = cleanGuid(resolved.type.id);
      values.projectTypeName = resolved.type.name;
    }
  }
  if (resolved.practiceArea) {
    values.practiceAreaId = cleanGuid(resolved.practiceArea.id);
    values.practiceAreaName = resolved.practiceArea.name;
  }
  return values;
}

/** The commit result of `spaarke_commit_record_create` (task 026): `{ id, number, title, consoleLink, warnings[] }`. */
export interface CommitResult {
  id: string;
  number: string | null;
  title: string | null;
  consoleLink: string | null;
  warnings: string[];
}

/** The commit result, or null when it carries no record id. */
export function parseCommit(structured: unknown): CommitResult | null {
  if (!isRecord(structured)) return null;
  const id = guidOrNull(structured.id);
  if (!id) return null;
  const text = (v: unknown) => (typeof v === 'string' && v.trim() !== '' ? v : null);
  return {
    id,
    number: text(structured.number),
    title: text(structured.title),
    consoleLink: text(structured.consoleLink),
    warnings: Array.isArray(structured.warnings)
      ? structured.warnings.filter((w): w is string => typeof w === 'string' && w.trim() !== '')
      : [],
  };
}
