/**
 * The confirm card's tool calls, each behind one small function (spaarkeai-mcp-bff-api-r3 task 044). Every call the confirm card makes to the
 * server is here and nowhere else, so a review can check them against the real tools in one place:
 *
 *  - `readProposal`     -> `spaarke_get_record_draft { draftId }`                                    (task 024, extended for update drafts by 042)
 *  - `saveProposal`     -> `spaarke_save_record_changes { draftId, action: "save", fields, lookupPicks, saveFile?, idempotencyKey }`  (task 043)
 *  - `discardProposal`  -> `spaarke_save_record_changes { draftId, action: "discard", idempotencyKey }`  (task 043; Cancel, FR-11c)
 *  - `readConsoleLink`  -> `spaarke_get_record_card { recordType, recordId }` for the Open in Spaarke link (task 012, already shipped; summary mode's call)
 *
 * The argument names and result fields are ASSUMPTIONS A1-A13 (`proposal.ts` header and `notes/task-044-notes.md`). Reason codes used:
 * `record.draft_not_found`, `record.draft_store_unavailable` (RecordDraftStore), `record.changed` (task 041/043, "The record changed; ask again.").
 *
 * Every failure becomes one plain sentence; the tool's own message text is shown only for a save refusal (the POML asks for it) and only as a
 * string the tool sent, never a value the widget built. Nothing here throws; nothing is logged.
 */
import type { WidgetMcpTransport, WidgetToolResult } from '../../../shared/mcp/widgetMcpTransport';
import {
  CARD_TOOL,
  parseCardResult,
  type RecordCard,
  type RecordType,
} from '../card/cardData';
import { parseProposal, buildDiscardArguments, type Proposal } from './proposal';

/** The app-only tool that reads a draft (create or update). */
export const DRAFT_TOOL = 'spaarke_get_record_draft';
/** The app-only tool that saves the ticked changes (action save) or deletes the proposal (action discard). */
export const SAVE_TOOL = 'spaarke_save_record_changes';

/** `record.changed`: the row version moved since the proposal was staged; nothing was written (FR-12a). */
export const CHANGED_REASON = 'record.changed';
export const DRAFT_NOT_FOUND_REASON = 'record.draft_not_found';
export const DRAFT_UNAVAILABLE_REASON = 'record.draft_store_unavailable';
/** `mcp.idempotency_in_progress`: the same key is still being processed by the server; the outcome is not known yet. */
export const IN_PROGRESS_REASON = 'mcp.idempotency_in_progress';

/** One-line texts of the confirm card. Plain words; no code, no tool name. */
export const CONFIRM_MESSAGES = {
  malformed: 'The change could not be read. Ask Copilot to update the record again.',
  notFound: 'This change was not found. It may have expired or already been saved. Ask Copilot to update the record again.',
  signIn: 'Spaarke could not tell who you are. Sign in again, then ask Copilot to update the record.',
  unavailable: 'Spaarke could not read the change just now. Ask Copilot to update the record again in a moment.',
  host: 'Your host did not answer. Ask Copilot to update the record again in a moment.',
  generic: 'The change could not be read. Ask Copilot to update the record again.',
  changed: 'The record changed; ask again.',
  unchanged: 'No change is needed: those values are already set.',
  saveUnknown:
    'Your host did not answer, so Spaarke cannot tell whether the changes were saved. Press Save to try again, or check the record.',
  saveInProgress: 'Your earlier Save is still being processed. Press Save again in a moment to see how it ended.',
  saveRefused: 'The changes could not be saved.',
  cancelled: 'Cancelled. Nothing was saved.',
  cancelMaybeSaved: 'Your earlier Save may have gone through; open the record to check.',
  cancelUnconfirmed:
    'Spaarke could not confirm that the change was discarded. Nothing was saved; it will expire on its own.',
  linkNotOpened: 'Your host did not open that link. Open the record from the Spaarke Console.',
  warningFile: 'The changes were saved, but the file could not be saved to the documents.',
} as const;

export type ReadOutcome =
  | { status: 'ok'; proposal: Proposal }
  | { status: 'failed'; kind: 'not-found' | 'error'; message: string };

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function readFailure(reasonCode: string | undefined): ReadOutcome {
  switch (reasonCode) {
    case DRAFT_NOT_FOUND_REASON:
      return { status: 'failed', kind: 'not-found', message: CONFIRM_MESSAGES.notFound };
    case 'DATAVERSE_USER_CONTEXT_REQUIRED':
      return { status: 'failed', kind: 'error', message: CONFIRM_MESSAGES.signIn };
    case DRAFT_UNAVAILABLE_REASON:
      return { status: 'failed', kind: 'error', message: CONFIRM_MESSAGES.unavailable };
    default:
      return {
        status: 'failed',
        kind: 'error',
        message: reasonCode && reasonCode.startsWith('widget.') ? CONFIRM_MESSAGES.host : CONFIRM_MESSAGES.generic,
      };
  }
}

/** Reads the proposal of one update draft. An error, a create draft or an unreadable body is one failed outcome, never an exception. */
export async function readProposal(transport: WidgetMcpTransport, draftId: string): Promise<ReadOutcome> {
  const result = await transport.callTool(DRAFT_TOOL, { draftId });
  if (result.isError === true) return readFailure(result.reasonCode);
  const proposal = parseProposal(result.structuredContent);
  return proposal
    ? { status: 'ok', proposal }
    : { status: 'failed', kind: 'error', message: CONFIRM_MESSAGES.malformed };
}

/** What Save did. `saved` carries the summary card when the tool sent a readable one (else the widget reads the card itself). */
export type SaveOutcome =
  | { status: 'saved'; card: RecordCard | null; fileWarning: boolean }
  | { status: 'changed' }
  // The host gave no answer at all: the write may or may not have happened. A retry re-sends the same key.
  | { status: 'unknown'; inProgress: boolean }
  | { status: 'refused'; message: string };

/** The message the tool sent in its failure body (`{ reasonCode, message, status }`), when it sent one. */
function toolMessage(result: WidgetToolResult): string | null {
  const message = result.structuredContent?.message;
  return typeof message === 'string' && message.trim().length > 0 ? message : null;
}

/** Calls Save once. The caller keeps the key it sent when the outcome is `unknown`, and drops it for every other outcome. */
export async function saveProposal(
  transport: WidgetMcpTransport,
  args: Record<string, unknown>,
  record: { recordType: RecordType; recordId: string }
): Promise<SaveOutcome> {
  const result = await transport.callTool(SAVE_TOOL, args);
  if (result.isError === true) {
    if (result.reasonCode === CHANGED_REASON) return { status: 'changed' };
    // The server is still working on this very key (a retry arrived first): not a refusal; the next press re-sends the same key.
    if (result.reasonCode === IN_PROGRESS_REASON) return { status: 'unknown', inProgress: true };
    // A failure with no tool body (`widget.*`) is the transport's: no domain answer, so the outcome is unknown.
    if (!result.structuredContent) return { status: 'unknown', inProgress: false };
    return { status: 'refused', message: toolMessage(result) ?? CONFIRM_MESSAGES.saveRefused };
  }
  const body = result.structuredContent;
  const warnings = isRecord(body) && Array.isArray(body.warnings) ? body.warnings.filter(w => typeof w === 'string' && w.trim() !== '') : [];
  // The write happened: an unreadable card is not a failure, the widget reads the record's card itself instead.
  const outcome = parseCardResult(result, { ...record, mode: 'summary' });
  return { status: 'saved', card: outcome.status === 'card' ? outcome.card : null, fileWarning: warnings.length > 0 };
}

/** `discarded`: the proposal was deleted; `gone`: it was already gone (expired, or consumed by a Save); `unconfirmed`: no answer. */
export type DiscardOutcome = 'discarded' | 'gone' | 'unconfirmed';

/** Calls Cancel once. The card decides what a proposal that is already gone means (it depends on whether a Save may be outstanding). */
export async function discardProposal(
  transport: WidgetMcpTransport,
  draftId: string,
  idempotencyKey: string
): Promise<DiscardOutcome> {
  const result = await transport.callTool(SAVE_TOOL, buildDiscardArguments(draftId, idempotencyKey));
  if (result.isError !== true) return 'discarded';
  return result.reasonCode === DRAFT_NOT_FOUND_REASON ? 'gone' : 'unconfirmed';
}

/** The Open in Spaarke link of the record, read through the card tool summary mode uses; `null` when it cannot be read. */
export async function readConsoleLink(
  transport: WidgetMcpTransport,
  record: { recordType: RecordType; recordId: string }
): Promise<string | null> {
  const result = await transport.callTool(CARD_TOOL, { recordType: record.recordType, recordId: record.recordId });
  const outcome = parseCardResult(result, { ...record, mode: 'summary' });
  return outcome.status === 'card' ? outcome.card.consoleLink : null;
}
