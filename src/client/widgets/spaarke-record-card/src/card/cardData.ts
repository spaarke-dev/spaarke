/**
 * The data the record card widget reads (spaarkeai-mcp-bff-api-r3 task 013; spec FR-07, FR-08, FR-09, NFR-07), parsed defensively.
 *
 * Two results reach the widget, both from the tools of task 012 (`Api/Mcp/LegalOperations/Records/`):
 *  - the OPENING result, the `structuredContent` of the model-visible `spaarke_show_record`: `{ recordType, recordId, mode }`. It names the record
 *    and the card mode; it carries no field value (the model sees nothing but number, title, type and practice area, ADR-015);
 *  - the CARD, the `structuredContent` of the app-only `spaarke_get_record_card` that the widget calls itself:
 *    `{ recordType, recordId, rowVersion, consoleLink, fields: [{ key, label, editable, value?, id?, truncated? }] }`.
 *
 * Field-level security (NFR-07): the tool LEAVES OUT a field the caller may not read, so a field that is not in `fields` is never drawn (no empty
 * row, no placeholder that would imply the field is blank). A field that IS in `fields` with no value is a readable, blank field.
 *
 * Nothing here throws: a result that does not have the documented shape is a `malformed` outcome the widget shows as one plain sentence.
 */
import { cleanGuid, normalizeRecordRef } from '@spaarke/ui-components/utils/guid';
import type { WidgetToolResult } from '../../../shared/mcp/widgetMcpTransport';

/** The app-only tool the widget calls (the only tool it calls). */
export const CARD_TOOL = 'spaarke_get_record_card';

export type RecordType = 'matter' | 'project';

/** The two card modes of FR-09: `summary` (this task) and `confirm` (task 044). */
export type CardMode = 'summary' | 'confirm';

/** `record.not_found`: a record that does not exist and one the caller may not read are the same answer (task 012). */
export const NOT_FOUND_REASON = 'record.not_found';

/** `record.ambiguous`: the show tool found several records; the model asks the user which one (task 012). */
export const AMBIGUOUS_REASON = 'record.ambiguous';

/** The record the widget opens, from the opening result. */
export interface OpeningRecord {
  recordType: RecordType;
  /** Bare lowercase GUID (ADR-044). */
  recordId: string;
  mode: CardMode;
}

/** A failed tool answer, shown as one line (`ambiguous` is not an error: Copilot is asking the user which record). */
export type CardFailure = { status: 'failed'; kind: CardFailureKind; message: string };

export type OpeningOutcome =
  | { status: 'opening'; opening: OpeningRecord }
  // The opening result of `spaarke_update_record` (task 044): `{ draftId, mode: 'confirm' }`. It names the proposal, not the record; the confirm
  // card reads the record id and the changes from the proposal itself.
  | { status: 'confirm'; draftId: string }
  // `spaarke_update_record` staged nothing because every value was already set: `{ mode: 'unchanged', recordType }`. There is no card to draw.
  | { status: 'unchanged' }
  | { status: 'malformed' }
  // `spaarke_show_record` itself failed: its structuredContent is a failure body `{ reasonCode, message, status, candidates? }`.
  | CardFailure;

export interface CardField {
  key: string;
  label: string;
  editable: boolean;
  /** The text to show; `null` when the field has no text (blank, or a lookup the tool sent without a name; see `id`). */
  value: string | null;
  /** The lookup's record id when the tool sent one; a field with an id but no value is NOT blank (K2). */
  id: string | null;
  /** The value was cut by the tool to keep the result small. */
  truncated: boolean;
}

export interface RecordCard {
  recordType: RecordType;
  recordId: string;
  /** The row version as text (used by confirm mode, task 044); `null` when the tool sent none. */
  rowVersion: string | null;
  /** The Open in Spaarke link, an absolute http(s) URL; `null` when the tool sent none or it is not one. */
  consoleLink: string | null;
  /** The fields in the tool's order. Only fields the caller may read are present. */
  fields: CardField[];
}

export type CardFailureKind = 'not-found' | 'ambiguous' | 'error';

export type CardOutcome =
  | { status: 'card'; card: RecordCard }
  | CardFailure;

/** One-line texts of the error state. Plain words; no code, no tool name. */
export const MESSAGES = {
  malformed: 'The record card could not be read. Ask Copilot to show the record again.',
  notFound: 'This record was not found, or you can no longer open it.',
  ambiguous: 'More than one record matches; Copilot will ask which one.',
  signIn: 'Spaarke could not tell who you are. Sign in again, then ask Copilot to show the record.',
  unavailable: 'Spaarke could not check your access to this record right now. Ask again in a moment.',
  host: 'Your host did not answer. Ask Copilot to show the record again in a moment.',
  generic: 'The record card could not be read. Ask Copilot to show the record again.',
  // A refusal of another tool (the update tool opened this card): the tool's reply to the user says why; the card names no tool.
  notOpened: "Spaarke could not open this card; Copilot's reply says why.",
} as const;

/** Reason codes the show tool never emits (update, file, MCP-host and inquiry refusals): the card says only that it did not open. */
export function isForeignReason(reasonCode: string | null | undefined): boolean {
  if (!reasonCode) return false;
  return (
    reasonCode === 'record.field_not_editable' ||
    reasonCode.startsWith('record.files_') ||
    reasonCode.startsWith('mcp.') ||
    reasonCode.startsWith('inquiry.')
  );
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function text(value: unknown): string | null {
  return typeof value === 'string' && value.trim().length > 0 ? value : null;
}

/** The record type the widget knows, or `null` (anything else, including a table name, is not a card the widget draws). */
export function recordTypeOf(value: unknown): RecordType | null {
  return value === 'matter' || value === 'project' ? value : null;
}

/** Only an absolute http(s) URL is ever handed to the host's openLink; anything else is no link at all. */
export function safeLink(value: unknown): string | null {
  const link = text(value);
  if (!link) return null;
  try {
    const url = new URL(link);
    return url.protocol === 'https:' || url.protocol === 'http:' ? url.toString() : null;
  } catch {
    return null;
  }
}

/** The opening result of the tool call that opened the widget: `spaarke_show_record` (summary) or `spaarke_update_record` (confirm, task 044). */
export function parseOpening(structured: unknown): OpeningOutcome {
  if (!isRecord(structured)) return { status: 'malformed' };
  // The show tool itself failed: say why in one line instead of calling the body unreadable.
  const reasonCode = text(structured.reasonCode);
  if (reasonCode) return failureOf(reasonCode);
  // The update tool's opening names a proposal (a draft id), not a record.
  if (structured.mode === 'confirm') {
    const draftId = normalizeRecordRef('draft', structured.draftId)?.id;
    if (draftId) return { status: 'confirm', draftId };
  }
  if (structured.mode === 'unchanged') return { status: 'unchanged' };
  const recordType = recordTypeOf(structured.recordType);
  // A record id that is not a GUID names no record (ADR-044: bare lowercase GUID).
  const recordId = normalizeRecordRef(recordType ?? '', structured.recordId)?.id ?? '';
  if (!recordType || !recordId) return { status: 'malformed' };
  // An absent mode is the summary (the only card the show tool opens); a mode the widget does not know is not guessed at.
  const mode = structured.mode === undefined ? 'summary' : structured.mode;
  if (mode !== 'summary' && mode !== 'confirm') return { status: 'malformed' };
  return { status: 'opening', opening: { recordType, recordId, mode } };
}

function parseField(raw: unknown): CardField | null {
  if (!isRecord(raw)) return null;
  const key = text(raw.key);
  const label = text(raw.label);
  if (!key || !label) return null;
  return {
    key,
    label,
    editable: raw.editable === true,
    value: typeof raw.value === 'string' && raw.value.trim().length > 0 ? raw.value : null,
    id: text(raw.id),
    truncated: raw.truncated === true,
  };
}

/** The failure to show for a tool answer that is an error (`isError`) or no answer at all (a transport reason code, `widget.*`). */
export function failureOf(reasonCode: string | null | undefined): CardFailure {
  switch (reasonCode) {
    case NOT_FOUND_REASON:
      return { status: 'failed', kind: 'not-found', message: MESSAGES.notFound };
    case AMBIGUOUS_REASON:
      return { status: 'failed', kind: 'ambiguous', message: MESSAGES.ambiguous };
    case 'DATAVERSE_USER_CONTEXT_REQUIRED':
      return { status: 'failed', kind: 'error', message: MESSAGES.signIn };
    case 'ACCESS_CHECK_UNAVAILABLE':
    case 'record.unavailable':
      return { status: 'failed', kind: 'error', message: MESSAGES.unavailable };
    default:
      if (isForeignReason(reasonCode)) return { status: 'failed', kind: 'error', message: MESSAGES.notOpened };
      return {
        status: 'failed',
        kind: 'error',
        message: reasonCode && reasonCode.startsWith('widget.') ? MESSAGES.host : MESSAGES.generic,
      };
  }
}

/**
 * The card the tool answered with, for the record the widget asked for. An answer for a different record or type (compared with `cleanGuid`,
 * ADR-044) is malformed: the widget never shows another record's values under this record's name.
 */
export function parseCardResult(result: WidgetToolResult | null | undefined, asked: OpeningRecord): CardOutcome {
  if (!result) return { status: 'failed', kind: 'error', message: MESSAGES.malformed };
  if (result.isError === true) return failureOf(result.reasonCode);

  const body = result.structuredContent;
  if (!isRecord(body) || !Array.isArray(body.fields)) {
    return { status: 'failed', kind: 'error', message: MESSAGES.malformed };
  }
  const recordType = recordTypeOf(body.recordType);
  const recordId = cleanGuid(text(body.recordId));
  if (recordType !== asked.recordType || recordId !== cleanGuid(asked.recordId)) {
    return { status: 'failed', kind: 'error', message: MESSAGES.malformed };
  }

  const fields = body.fields.flatMap(raw => {
    const field = parseField(raw);
    return field ? [field] : [];
  });
  return {
    status: 'card',
    card: {
      recordType,
      recordId,
      rowVersion: text(body.rowVersion),
      consoleLink: safeLink(body.consoleLink),
      fields,
    },
  };
}
