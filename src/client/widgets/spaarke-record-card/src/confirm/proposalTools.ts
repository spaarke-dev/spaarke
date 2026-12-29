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
 * `record.draft_not_found`, `record.draft_store_unavailable` (RecordDraftStore), `record.changed` (task 041/043, "The record changed; ask again."),
 * `record.save_outcome_unknown`, `mcp.idempotency_key_reused`, `mcp.idempotency_in_progress`, `record.already_saved`, `record.file_not_saved` (043),
 * `record.proposal_too_large` (042/043 fix round 2: the view over 64 KiB; read and Save both answer it).
 *
 * Every failure becomes one plain sentence; the tool's own message text is shown only for a save refusal (the POML asks for it) and only as a
 * string the tool sent, never a value the widget built. Nothing here throws; nothing is logged.
 */
import type { WidgetMcpTransport, WidgetToolResult } from '../../../shared/mcp/widgetMcpTransport';
import { CARD_TOOL, parseCardResult, type RecordCard, type RecordType } from '../card/cardData';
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
/** `record.save_outcome_unknown`: an earlier Save of this proposal ended with no answer the server could settle; the record may have been written. */
export const OUTCOME_UNKNOWN_REASON = 'record.save_outcome_unknown';
/**
 * `mcp.idempotency_key_reused`: a Save of this proposal went through earlier and this press sent other choices (the key is the proposal), so
 * nothing new was written (fix round 2, K1).
 */
export const KEY_REUSED_REASON = 'mcp.idempotency_key_reused';
/** `record.already_saved`: a Save of this proposal went through earlier (Cancel found nothing left to discard). */
export const ALREADY_SAVED_REASON = 'record.already_saved';
/** `record.file_not_saved`: a file-only Save saved no file; nothing was written and the proposal is kept. */
export const FILE_NOT_SAVED_REASON = 'record.file_not_saved';
/** `record.proposal_too_large`: the proposal's view does not fit the result limit; reading or saving it again gives the same answer. */
export const PROPOSAL_TOO_LARGE_REASON = 'record.proposal_too_large';

/** One-line texts of the confirm card. Plain words; no code, no tool name. */
export const CONFIRM_MESSAGES = {
  malformed: 'The change could not be read. Ask Copilot to update the record again.',
  notFound:
    'This change was not found. It may have expired or already been saved. Ask Copilot to update the record again.',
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
  fileNotSaved: 'The file could not be saved to the documents. Nothing was changed. You can press Save to try again.',
  saveMaybeSaved:
    'Spaarke cannot tell whether your earlier Save went through. Open the record to check before you try again.',
  saveMaybeSavedHint: 'Open the record to check whether the changes were saved.',
  saveAlreadySaved: 'These changes were already saved with other choices. Open the record to check.',
  saveAlreadySavedHint: 'Open the record to check.',
  saveGoneHint: 'Nothing more can be saved here. Cancel, then ask Copilot to update the record again.',
  tooLarge: 'This change is too large to show on the record card. Stage it again with shorter values or fewer files.',
  cancelled: 'Cancelled. Nothing was saved.',
  cancelMaybeSaved: 'Your earlier Save may have gone through; open the record to check.',
  cancelAlreadySaved: 'These changes were already saved, so there is nothing to cancel.',
  cancelUnconfirmed:
    'Spaarke could not confirm that the change was discarded. Nothing was saved; it will expire on its own.',
  linkNotOpened: 'Your host did not open that link. Open the record from the Spaarke Console.',
  savedFile: 'The file was saved.',
} as const;

export type ReadOutcome =
  | { status: 'ok'; proposal: Proposal }
  | { status: 'failed'; kind: 'not-found' | 'error'; message: string };

/** The message the tool sent in its failure body (`{ reasonCode, message, status }`), when it sent one. */
function toolMessage(result: WidgetToolResult): string | null {
  const message = result.structuredContent?.message;
  return typeof message === 'string' && message.trim().length > 0 ? message : null;
}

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
  if (result.isError === true) {
    // Too large to show: the server's own words say what to do (stage it again smaller); retrying the read cannot help.
    if (result.reasonCode === PROPOSAL_TOO_LARGE_REASON)
      return { status: 'failed', kind: 'error', message: toolMessage(result) ?? CONFIRM_MESSAGES.tooLarge };
    return readFailure(result.reasonCode);
  }
  const proposal = parseProposal(result.structuredContent);
  return proposal
    ? { status: 'ok', proposal }
    : { status: 'failed', kind: 'error', message: CONFIRM_MESSAGES.malformed };
}

/** What Save did. `saved` carries the summary card when the tool sent a readable one (else the widget reads the card itself). */
export type SaveOutcome =
  | { status: 'saved'; card: RecordCard | null; warnings: string[]; notices: string[]; fileOnly: boolean }
  | { status: 'changed' }
  // The host gave no answer at all: the write may or may not have happened. A retry re-sends the same key.
  | { status: 'unknown'; inProgress: boolean }
  // The SERVER says the outcome of an earlier Save is not known (record.save_outcome_unknown, mcp.idempotency_key_reused): the key is kept,
  // Save stays off, the user opens the record to check.
  | { status: 'maybe-saved' }
  // The SERVER says a Save of this proposal already went through and this press sent other choices (mcp.idempotency_key_reused): nothing new
  // was written. Save stays off; the user opens the record to check.
  | { status: 'already-saved' }
  // The proposal is gone (record.draft_not_found: expired, saved or discarded): there is nothing left to save.
  | { status: 'gone' }
  | { status: 'refused'; message: string };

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
    if (result.reasonCode === OUTCOME_UNKNOWN_REASON) return { status: 'maybe-saved' };
    if (result.reasonCode === KEY_REUSED_REASON) return { status: 'already-saved' };
    if (result.reasonCode === DRAFT_NOT_FOUND_REASON) return { status: 'gone' };
    // A failure with no tool body (`widget.*`) is the transport's: no domain answer, so the outcome is unknown.
    if (!result.structuredContent) return { status: 'unknown', inProgress: false };
    // A file-only Save that saved no file: nothing was written, the proposal is kept and Save stays usable (a new key on the next press).
    if (result.reasonCode === FILE_NOT_SAVED_REASON)
      return { status: 'refused', message: toolMessage(result) ?? CONFIRM_MESSAGES.fileNotSaved };
    return { status: 'refused', message: toolMessage(result) ?? CONFIRM_MESSAGES.saveRefused };
  }
  const body = result.structuredContent;
  // `warnings` = one user-facing line per file NOT saved; `notices` = information only (e.g. indexing delayed). Both are shown as sent.
  const lines = (value: unknown): string[] =>
    Array.isArray(value) ? value.filter((w): w is string => typeof w === 'string' && w.trim() !== '') : [];
  const warnings = isRecord(body) ? lines(body.warnings) : [];
  const notices = isRecord(body) ? lines(body.notices) : [];
  // The write happened: an unreadable card is not a failure, the widget reads the record's card itself instead. The server omits `fields` when
  // its own card read failed, and an empty list is treated the same way: never an empty card.
  const outcome = parseCardResult(result, { ...record, mode: 'summary' });
  const card = outcome.status === 'card' && outcome.card.fields.length > 0 ? outcome.card : null;
  const fileOnly = Array.isArray(args.fields) && args.fields.length === 0;
  return { status: 'saved', card, warnings, notices, fileOnly };
}

/** The record of a proposal, as the model knows it. */
export function recordName(proposal: Proposal): string {
  return `${proposal.recordType} ${proposal.recordNumber ?? proposal.recordId}`;
}

/** The find tool reads the search index, which follows a save with a delay. */
const SEARCH_LAGS = 'Spaarke search can show the old values for a while.';

/**
 * What the model is told once Save has an answer (#4850): it cannot see the card, so it would go on saying that the change is waiting. It names what
 * was saved (the user may have unticked a change) and never reports a doubtful outcome as saved or as not saved. It also says that search lags: live, the
 * model checked a confirmed save with a search, got the old value from the index and answered that it could not confirm the save.
 */
export function saveContext(
  outcome: SaveOutcome,
  proposal: Proposal,
  args: Record<string, unknown>,
  earlierUnknown: boolean
): string {
  const record = recordName(proposal);
  const notKnown = `The user pressed Save on the Spaarke card for ${record}, but it is not known whether the changes were saved. Do not say either. ${SEARCH_LAGS} Show the record by its number so the user can check it.`;
  switch (outcome.status) {
    case 'saved': {
      const fields = Array.isArray(args.fields) ? args.fields : [];
      const labels = proposal.changes.filter(c => fields.includes(c.field)).map(c => c.label);
      const parts = [`The user pressed Save on the Spaarke card for ${record}.`];
      if (labels.length > 0) parts.push(`These changes are saved in Spaarke: ${labels.join(', ')}.`);
      // A warning is one line per file that was NOT saved, so with one the files are never called saved as a whole.
      if (args.saveFile === false)
        parts.push('The attached files were not saved to its documents: the user chose not to.');
      else if (args.saveFile === true && outcome.warnings.length === 0)
        parts.push('The attached files are saved to its documents.');
      else if (args.saveFile === true)
        parts.push('The attached files are saved to its documents, except as follows.', ...outcome.warnings);
      return [
        ...parts,
        'Nothing on that card is waiting to be saved.',
        `Spaarke confirmed this, so it needs no check. ${SEARCH_LAGS}`,
      ].join(' ');
    }
    case 'unknown':
    case 'maybe-saved':
      return notKnown;
    case 'already-saved':
      return `Changes from the Spaarke card for ${record} were already saved earlier. The last Save changed nothing more. ${SEARCH_LAGS} Showing the record by its number opens its current values for the user.`;
    case 'gone':
      return `The proposal on the Spaarke card for ${record} no longer exists: it expired, was cancelled or was already saved. ${SEARCH_LAGS} Showing the record by its number opens its current values for the user.`;
    default:
      // This text replaces the previous one: a refusal does not settle an earlier Save that got no answer.
      if (earlierUnknown) return notKnown;
      return `The user pressed Save on the Spaarke card for ${record}, but Spaarke refused it and that Save changed nothing.`;
  }
}

/**
 * `discarded`: the proposal was deleted; `gone`: it was already gone (expired, or consumed by a Save); `unconfirmed`: no answer;
 * `already-saved`: the server says a Save of it went through (`record.already_saved`); `maybe-saved`: the server says an earlier Save may have
 * gone through (`record.save_outcome_unknown`).
 */
export type DiscardOutcome = 'discarded' | 'gone' | 'unconfirmed' | 'already-saved' | 'maybe-saved';

/** Calls Cancel once. The card decides what a proposal that is already gone means (it depends on whether a Save may be outstanding). */
export async function discardProposal(
  transport: WidgetMcpTransport,
  draftId: string,
  idempotencyKey: string
): Promise<DiscardOutcome> {
  const result = await transport.callTool(SAVE_TOOL, buildDiscardArguments(draftId, idempotencyKey));
  if (result.isError !== true) return 'discarded';
  switch (result.reasonCode) {
    case DRAFT_NOT_FOUND_REASON:
      return 'gone';
    case ALREADY_SAVED_REASON:
      return 'already-saved';
    case OUTCOME_UNKNOWN_REASON:
      return 'maybe-saved';
    default:
      return 'unconfirmed';
  }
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
