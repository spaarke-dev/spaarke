/**
 * Reads the result of `spaarke_compose_email` (spaarkeai-mcp-bff-api-r2 task 040) as the widget needs it.
 *
 * The host hands the widget the `structuredContent` of the tool call that opened it (`useMcpHost().toolResult`):
 *   success: `{ draft: { to, cc, subject, body, bodyFormat: 'HTML', regarding: { entityType: 'sprk_matter', id, name },
 *             suggestedDocuments: [{ id, name, sizeBytes? }] } }` (sizeBytes: the stored file size, omitted when unknown)
 *   failure: `{ reasonCode, message, status, correlationId? }` (McpToolResults.cs), which the widget shows as a plain sentence.
 *
 * Nothing here trusts the shape: a draft without a matter is refused (the send tool needs one), and every string list drops what is
 * not a non-empty string. Text from the draft is model output and is only ever handed to the composer as data (the composer's rich
 * editor parses the body; this file never renders it).
 */

export const MATTER_ENTITY = 'sprk_matter';

export interface SuggestedDocument {
  id: string;
  name: string;
  /** The stored file size in bytes; absent when the tool did not know it. */
  sizeBytes?: number;
}

export interface ComposeDraft {
  to: string[];
  cc: string[];
  subject: string;
  /** Rich (HTML) body, as the composer's editor takes it. */
  body: string;
  regarding: { id: string; name?: string };
  suggestedDocuments: SuggestedDocument[];
}

export type ParsedCompose =
  | { status: 'draft'; draft: ComposeDraft }
  /** The tool refused or failed: `message` is the tool's own sentence. */
  | { status: 'failed'; message: string }
  /** The result is not a draft this widget can open. */
  | { status: 'invalid'; message: string };

export const NO_DRAFT_MESSAGE = 'The compose result had no email draft. Ask for the draft again in the chat.';
export const NO_MATTER_MESSAGE =
  'The draft names no matter, and an email here is always filed under a matter. Ask again in the chat.';

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function strings(value: unknown): string[] {
  return Array.isArray(value) ? value.filter((v): v is string => typeof v === 'string' && v.trim().length > 0) : [];
}

function nonEmpty(value: unknown): string | undefined {
  return typeof value === 'string' && value.trim().length > 0 ? value : undefined;
}

/** Braces do not matter to a Dataverse id; the tools and the composer take it bare. */
function bareId(value: unknown): string | undefined {
  const id = nonEmpty(value);
  return id ? id.replace(/[{}]/g, '').trim() : undefined;
}

/** A stored file size: a non-negative finite number; anything else (text, negative, NaN, Infinity) is "unknown". */
function sizeOf(value: unknown): number | undefined {
  return typeof value === 'number' && Number.isFinite(value) && value >= 0 ? value : undefined;
}

export function parseComposeResult(structured: unknown): ParsedCompose {
  if (!isRecord(structured)) return { status: 'invalid', message: NO_DRAFT_MESSAGE };

  const draft = structured['draft'];
  if (!isRecord(draft)) {
    const message = nonEmpty(structured['message']);
    return message && nonEmpty(structured['reasonCode'])
      ? { status: 'failed', message }
      : { status: 'invalid', message: NO_DRAFT_MESSAGE };
  }

  const regarding = isRecord(draft['regarding']) ? draft['regarding'] : undefined;
  const matterId = regarding && regarding['entityType'] === MATTER_ENTITY ? bareId(regarding['id']) : undefined;
  if (!regarding || !matterId) return { status: 'invalid', message: NO_MATTER_MESSAGE };

  const seen = new Set<string>();
  const suggestedDocuments: SuggestedDocument[] = [];
  if (Array.isArray(draft['suggestedDocuments'])) {
    for (const row of draft['suggestedDocuments']) {
      if (!isRecord(row)) continue;
      const id = bareId(row['id']);
      const name = nonEmpty(row['name']);
      if (!id || !name || seen.has(id.toLowerCase())) continue;
      seen.add(id.toLowerCase());
      const sizeBytes = sizeOf(row['sizeBytes']);
      suggestedDocuments.push(sizeBytes === undefined ? { id, name } : { id, name, sizeBytes });
    }
  }

  return {
    status: 'draft',
    draft: {
      to: strings(draft['to']),
      cc: strings(draft['cc']),
      subject: typeof draft['subject'] === 'string' ? draft['subject'] : '',
      body: typeof draft['body'] === 'string' ? draft['body'] : '',
      regarding: { id: matterId, name: nonEmpty(regarding['name']) },
      suggestedDocuments,
    },
  };
}
