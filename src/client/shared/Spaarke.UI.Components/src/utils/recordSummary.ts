/**
 * Parse the value of a record's `sprk_recordsummary` column for display.
 *
 * The column holds one of two things:
 *
 *  1. A WorkProductEnvelope JSON string, written by the BFF when the
 *     `matter-summary` Binding (or chat) persists a summary
 *     (`WorkProductRecordPersister.cs` `WorkProductEnvelope`; contract
 *     `infra/dataverse/outputschemas/work-product-envelope-v1.schema.json`):
 *     `{ schemaVersion, generatedAt, payload: { tldr: string[], summary: string, ... }, ... }`
 *     with the payload shaped by `sum-chat-v1.schema.json`.
 *  2. Legacy plain text, from before the envelope existed or typed by hand.
 *
 * Record headers (MatterHeader, RecordHeader) show the summary in the shared
 * `AiSummaryPopover`. Without this helper an envelope would render as raw JSON.
 *
 * Pure and total: it never throws, and anything it cannot recognise as an
 * envelope is returned as plain text. No imports, so a PCF can take it through
 * the compiled deep path `@spaarke/ui-components/dist/utils/recordSummary`.
 */

/** What a record header shows for one summary value. */
export interface IParsedRecordSummary {
  /** The narrative text, or `null` when there is none. */
  summary: string | null;
  /** The TL;DR bullets joined one per line, or `null` when there are none. */
  tldr: string | null;
  /** The envelope's generation time as an ISO-8601 string, or `null` (plain text, or absent / unparseable). */
  generatedAt: string | null;
}

const EMPTY: IParsedRecordSummary = { summary: null, tldr: null, generatedAt: null };

/** A non-blank string, or `null`. */
function textOrNull(value: unknown): string | null {
  return typeof value === 'string' && value.trim().length > 0 ? value : null;
}

/** The input unchanged when `Date` can read it, else `null` (so the caller never renders "Invalid Date"). */
function isoOrNull(value: unknown): string | null {
  if (typeof value !== 'string' || value.length === 0) return null;
  return Number.isNaN(new Date(value).getTime()) ? null : value;
}

/** `tldr` is an array of bullets in the envelope; tolerate a bare string, drop blanks and non-strings. */
function joinTldr(value: unknown): string | null {
  if (typeof value === 'string') return textOrNull(value);
  if (!Array.isArray(value)) return null;
  const lines = value.filter((item): item is string => typeof item === 'string' && item.trim().length > 0);
  return lines.length > 0 ? lines.join('\n') : null;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/**
 * An envelope carries a `payload` object and/or the literal `schemaVersion` string.
 * A bare JSON object with neither is not ours; it falls through to plain text.
 */
function isEnvelope(value: unknown): value is Record<string, unknown> {
  return isRecord(value) && (isRecord(value.payload) || typeof value.schemaVersion === 'string');
}

/**
 * Parse a `sprk_recordsummary` column value.
 *
 * - Envelope: `payload.summary`, `payload.tldr` (joined), and `generatedAt`. Missing payload
 *   fields yield `null` for that member; an envelope with no usable payload yields `summary: null`
 *   (never the raw JSON).
 * - Plain text, or JSON that is not an envelope, or malformed JSON: `{ summary: <the text>, tldr: null, generatedAt: null }`.
 * - `null`, `undefined`, empty or whitespace-only, or a non-string: all `null`.
 */
export function parseRecordSummary(raw: string | null | undefined): IParsedRecordSummary {
  if (typeof raw !== 'string' || raw.trim().length === 0) return { ...EMPTY };

  const trimmed = raw.trim();
  if (trimmed.startsWith('{')) {
    try {
      const parsed: unknown = JSON.parse(trimmed);
      if (isEnvelope(parsed)) {
        const payload = isRecord(parsed.payload) ? parsed.payload : {};
        return {
          summary: textOrNull(payload.summary),
          tldr: joinTldr(payload.tldr),
          generatedAt: isoOrNull(parsed.generatedAt),
        };
      }
      // eslint-disable-next-line no-restricted-syntax -- malformed JSON is a legacy plain-text summary, shown as text below
    } catch {
      // Malformed JSON: fall through and show it as the plain text it is.
    }
  }

  return { summary: raw, tldr: null, generatedAt: null };
}
