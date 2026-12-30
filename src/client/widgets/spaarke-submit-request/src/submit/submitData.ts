/**
 * What the submit card reads and says (ui://spaarke/submit-request.html; spaarke-intake-pipeline-r1 task 044, FR-21): the opening result of
 * `spaarke_submit_request`, the answer of the app-only `spaarke_commit_request_submit`, and every text of the card.
 *
 * Nothing here throws: a result without the documented shape is `malformed` (opening) or an unknown outcome (submit).
 */
import { normalizeRecordRef } from '@spaarke/ui-components/utils/guid';
import type { WidgetToolResult } from '../../../shared/mcp/widgetMcpTransport';

/** The app-only write behind Submit. */
export const SUBMIT_TOOL = 'spaarke_commit_request_submit';

export const NDA = 'nda';
/** The choice that sends no type. */
export const UNDECIDED = 'undecided';
export type RequestChoice = typeof NDA | typeof UNDECIDED;

export const TEXT = {
  title: 'Submit a request',
  typeLabel: 'Request type',
  nda: 'NDA review',
  undecided: 'Let Spaarke decide',
  copy: 'A copy of this document goes to a new request that your team can open.',
  submit: 'Submit',
  submitting: 'Submitting…',
  submitted: 'Submitted',
  open: 'Open in Spaarke',
  linkNotOpened: 'Your host did not open that link. Open the request from the Spaarke Console.',
  noName: 'Document',
  typeLocked: 'The request type stays as it is until this document has an answer.',
  unknown: 'No answer arrived. The document may have been sent. Press Submit again to check: it is not sent twice.',
  failed: 'The document was not submitted. Ask Copilot to open the card again.',
  signIn: 'Spaarke could not tell who you are. Sign in again, then ask Copilot to open the card.',
  malformed: 'The submit card could not be read. Ask Copilot to open it again.',
  notOpened: "Spaarke could not open this card; Copilot's reply says why.",
} as const;

const SIGN_IN_REASON = 'DATAVERSE_USER_CONTEXT_REQUIRED';
const NOT_REVIEWABLE_REASON = 'INTAKE_NOT_REVIEWABLE';
const DISABLED_REASON = 'INTAKE_DISABLED';
const IN_PROGRESS_REASON = 'mcp.idempotency_in_progress';

export interface Opening {
  documentId: string;
  fileName: string | null;
  cardKey: string;
  offersNda: boolean;
  choice: RequestChoice;
}

export type OpeningOutcome =
  | { status: 'opening'; opening: Opening }
  | { status: 'failed'; message: string }
  | { status: 'malformed' };

/**
 * How a press ended.
 *  - `retry`: the document may have been sent, so the same press can be repeated, with the same type;
 *  - `chooseAnother`: this type is refused and nothing was sent, so the person can choose the other one;
 *  - `final`: refused, and no repeat helps.
 */
export type SubmitOutcome =
  | { status: 'submitted'; requestNumber: string | null; link: string | null }
  | { status: 'retry' | 'chooseAnother' | 'final'; message: string };

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function text(value: unknown): string | null {
  return typeof value === 'string' && value.trim().length > 0 ? value : null;
}

/** A bare lowercase GUID (ADR-044), or null. */
function guid(value: unknown): string | null {
  return normalizeRecordRef('id', value)?.id ?? null;
}

/** Only an absolute http(s) URL is ever handed to the host's openLink. */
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

/** The server's own words for a person (its INTAKE_ refusals), or the card's own line for any other refusal. */
function wordsOf(reasonCode: string, body: Record<string, unknown>, otherwise: string): string {
  if (reasonCode === SIGN_IN_REASON) return TEXT.signIn;
  return reasonCode.startsWith('INTAKE_') || reasonCode === IN_PROGRESS_REASON
    ? (text(body.message) ?? otherwise)
    : otherwise;
}

/** The result of the `spaarke_submit_request` call that opened the card. */
export function parseOpening(structured: unknown): OpeningOutcome {
  if (!isRecord(structured)) return { status: 'malformed' };
  const reasonCode = text(structured.reasonCode);
  if (reasonCode) return { status: 'failed', message: wordsOf(reasonCode, structured, TEXT.notOpened) };
  const documentId = guid(structured.documentId);
  const cardKey = guid(structured.cardKey);
  if (!documentId || !cardKey || !Array.isArray(structured.requestTypes)) return { status: 'malformed' };
  const offersNda = structured.requestTypes.includes(NDA);
  return {
    status: 'opening',
    opening: {
      documentId,
      fileName: text(structured.fileName),
      cardKey,
      offersNda,
      choice: offersNda && structured.requestType === NDA ? NDA : UNDECIDED,
    },
  };
}

/** The arguments of a press: the document, the card's key and, when one is chosen, the type. */
export function submitArguments(opening: Opening, choice: RequestChoice): Record<string, unknown> {
  return {
    documentId: opening.documentId,
    idempotencyKey: opening.cardKey,
    ...(choice === NDA ? { requestType: NDA } : {}),
  };
}

export function parseSubmit(result: WidgetToolResult): SubmitOutcome {
  const body = result.structuredContent;
  if (result.isError !== true) {
    // A success this card cannot read is not a failure: the document may have been sent.
    if (!isRecord(body) || !guid(body.requestId)) return { status: 'retry', message: TEXT.unknown };
    return { status: 'submitted', requestNumber: text(body.requestNumber), link: safeLink(body.link) };
  }

  // No answer of the tool itself: the transport's own reasons carry no body, and an unexpected server fault carries no reason.
  const reasonCode = isRecord(body) ? text(body.reasonCode) : null;
  if (!isRecord(body) || !reasonCode) return { status: 'retry', message: TEXT.unknown };
  const message = wordsOf(reasonCode, body, TEXT.failed);
  // Switched off is a 503 too, but pressing again does not help.
  if (reasonCode === DISABLED_REASON) return { status: 'final', message };
  if (body.status === 503 || reasonCode === IN_PROGRESS_REASON) return { status: 'retry', message };
  return { status: reasonCode === NOT_REVIEWABLE_REASON ? 'chooseAnother' : 'final', message };
}
