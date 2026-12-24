/**
 * The update proposal the confirm card shows and the Save payload it sends (spaarkeai-mcp-bff-api-r3 task 044; spec FR-10, FR-11, FR-12).
 *
 * ONE FILE HOLDS EVERY WIRE ASSUMPTION about tasks 042 and 043. Task 042 (`spaarke_update_record`) and 043 (`spaarke_save_record_changes`) were
 * being built in parallel when this was written, so the shapes below are read from 042's code in the working tree
 * (`GetRecordDraftTool.ProposalView` / `ChangeView` / `CandidateView`, `UpdateRecordTool.UpdateBody`) and from 043's POML (`tasks/043-*.poml`),
 * and are NOT yet merged or reviewed against the final tools. `proposalTools.ts` holds the tool calls; `notes/task-044-notes.md` lists each
 * assumption (A1-A13) so a review can check them against the real tools.
 *
 * OPEN (`spaarke_update_record`): `{ draftId, mode: "confirm", recordType, recordId }`; `{ mode: "unchanged", recordType }` when nothing was staged.  (A1)
 * READ (`spaarke_get_record_draft { draftId }`, an UPDATE draft; the create body plus `proposal`):
 *   {
 *     draftId, recordType: "matter"|"project", files: [{ name, sizeBytes, ... }], preFill: { stage, reasonCode? }?, expiresAt,    (A2)
 *     proposal: {                                                                                                                  (A3)
 *       recordId, recordNumber?, recordTitle?, saveFileToRecord?,
 *       changes:       [{ field, label, currentValue?, newValue?, source: "typed"|"file", included, targetEntity?, candidates?, selectedId? }],  (A4)
 *       fileProposals: [{ same shape; the job's proposals, empty until the pre-fill is done }]                                      (A5)
 *     }
 *   }
 *   `recordNumber` / `recordTitle` head the card like the summary card's number and title; absent = the generic "Proposed changes to this
 *   matter" header (A3). `candidates`: absent/null = not a lookup, [] = no match, one = matched exactly one row, several = the user picks
 *   (`[{ id, label }]`). A file-proposed lookup carries candidates like a typed one (decisions.md "Task 044 - lookups proposed from a file").
 *   A row with `targetEntity` set is a lookup: with no `candidates` at all it is NOT saveable (the server did not resolve it).          (A6)
 * SAVE (`spaarke_save_record_changes`): { draftId, action: "save", fields: string[], lookupPicks: { field: id }, saveFile?: boolean,
 *   idempotencyKey }; CANCEL: { draftId, action: "discard", idempotencyKey }. 043's POML names the inputs (draftId, the ticked field list, the
 *   chosen candidate per ambiguous lookup, saveFile, idempotencyKey) and the `discard` action but not the argument names.                (A7, A8)
 *
 * Field labels are the proposal's own (RecordFieldSets labels); the widget holds no field-name table. A lookup is recognised by its
 * `candidates`, never by a logical name. Every id is a bare lowercase GUID (ADR-044, `cleanGuid`). Pure: no I/O, nothing throws.
 */
import { cleanGuid, normalizeRecordRef } from '@spaarke/ui-components/utils/guid';
import { recordTypeOf, type RecordType } from '../card/cardData';

export type ChangeSource = 'typed' | 'file';

/** The pre-fill stages `spaarke_get_record_draft` reports (GetRecordDraftTool.StageText). */
export type PrefillStage = 'queued' | 'reading' | 'extracting' | 'done' | 'nothing_found' | 'not_configured' | 'failed';

/** Stages after which the proposal never changes again: polling stops on each. */
export const TERMINAL_STAGES: ReadonlySet<PrefillStage> = new Set<PrefillStage>([
  'done',
  'nothing_found',
  'not_configured',
  'failed',
]);

const STAGES: ReadonlySet<string> = new Set(['queued', 'reading', 'extracting', 'done', 'nothing_found', 'not_configured', 'failed']);

export interface Candidate {
  /** Bare lowercase GUID. */
  id: string;
  label: string;
}

export interface ProposalChange {
  /** The field-set key (`title`, `description`, ...): what Save sends back to name the field. */
  field: string;
  /** The proposal's own label for the field. */
  label: string;
  current: string | null;
  proposed: string | null;
  source: ChangeSource;
  /** The server's initial tick (FR-11: ticked unless told otherwise). */
  included: boolean;
  /** The lookup's candidates when the server resolved them; `null` when it sent none (a plain field, or a lookup it could not resolve). */
  candidates: Candidate[] | null;
  /** The server marks the field as a lookup (`targetEntity` set): with no `candidates` it cannot be saved. */
  isLookup: boolean;
}

export interface ProposalFile {
  name: string;
  sizeBytes: number;
}

export interface Proposal {
  draftId: string;
  recordType: RecordType;
  recordId: string;
  /** The record's number and title for the card header; `null` when the proposal carries none. */
  recordNumber: string | null;
  recordTitle: string | null;
  /** Typed changes first, then the file job's proposals (a field already typed is not proposed twice). */
  changes: ProposalChange[];
  files: ProposalFile[];
  /** The pre-fill job's stage; `null` when there is no file. */
  stage: PrefillStage | null;
  reasonCode: string | null;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function text(value: unknown): string | null {
  return typeof value === 'string' && value.trim().length > 0 ? value : null;
}

/** A bare lowercase GUID, or `null` when the value is not one (an id that is not a GUID names nothing). */
export function guidOrNull(value: unknown): string | null {
  return normalizeRecordRef('id', value)?.id ?? null;
}

function parseCandidates(raw: unknown): Candidate[] {
  if (!Array.isArray(raw)) return [];
  return raw.flatMap(c => {
    if (!isRecord(c)) return [];
    const id = guidOrNull(c.id);
    return id ? [{ id, label: text(c.label) ?? '(no name)' }] : [];
  });
}

function parseChanges(raw: unknown, defaultSource: ChangeSource): ProposalChange[] {
  if (!Array.isArray(raw)) return [];
  return raw.flatMap(entry => {
    if (!isRecord(entry)) return [];
    const field = text(entry.field);
    if (!field) return [];
    const source: ChangeSource = entry.source === 'file' ? 'file' : entry.source === 'typed' ? 'typed' : defaultSource;
    return [
      {
        field,
        label: text(entry.label) ?? field,
        current: text(entry.currentValue),
        proposed: text(entry.newValue),
        source,
        included: entry.included !== false,
        candidates: Array.isArray(entry.candidates) ? parseCandidates(entry.candidates) : null,
        isLookup: text(entry.targetEntity) !== null,
      },
    ];
  });
}

function parseStage(value: unknown): PrefillStage {
  return typeof value === 'string' && STAGES.has(value) ? (value as PrefillStage) : 'failed';
}

/**
 * The proposal of the `structuredContent` of `spaarke_get_record_draft`, or `null` when it is not a readable UPDATE proposal (a create draft
 * has no `recordId` or `changes`, so it is not one). Never throws.
 */
export function parseProposal(structured: unknown): Proposal | null {
  if (!isRecord(structured)) return null;
  const draftId = guidOrNull(structured.draftId);
  const recordType = recordTypeOf(structured.recordType);
  const body = isRecord(structured.proposal) ? structured.proposal : null;
  const recordId = body ? guidOrNull(body.recordId) : null;
  if (!draftId || !recordType || !body || !recordId) return null;
  if (!Array.isArray(body.changes) && !Array.isArray(body.fileProposals)) return null;

  // One row per field: the first entry of a field wins (a repeated field would be two rows saving one column).
  const typed = parseChanges(body.changes, 'typed').filter((c, i, all) => all.findIndex(o => o.field === c.field) === i);
  const seen = new Set(typed.map(c => c.field));
  const fromFile = parseChanges(body.fileProposals, 'file')
    .filter((c, i, all) => all.findIndex(o => o.field === c.field) === i)
    .filter(c => !seen.has(c.field));

  const files: ProposalFile[] = Array.isArray(structured.files)
    ? structured.files.flatMap(f =>
        isRecord(f) && typeof f.name === 'string'
          ? [{ name: f.name, sizeBytes: typeof f.sizeBytes === 'number' && Number.isFinite(f.sizeBytes) ? f.sizeBytes : 0 }]
          : []
      )
    : [];

  const preFill = isRecord(structured.preFill) ? structured.preFill : null;
  // A file with no pre-fill state yet is a job the server has queued but not started.
  const stage = files.length === 0 ? null : preFill ? parseStage(preFill.stage) : 'queued';

  return {
    draftId,
    recordType,
    recordId,
    recordNumber: text(body.recordNumber),
    recordTitle: text(body.recordTitle),
    changes: [...typed, ...fromFile],
    files,
    stage,
    reasonCode: preFill ? text(preFill.reasonCode) : null,
  };
}

// ---- the user's answers and the FR-11 rules ----------------------------------------------------------------------------------------

/** What the user has done to the card; everything else is derived from the proposal, so a re-read never loses an answer. */
export interface Selection {
  /** A tick the user changed, by field. A field not here is at its default. */
  ticked: Readonly<Record<string, boolean>>;
  /** The candidate chosen for each ambiguous lookup, by field. */
  picks: Readonly<Record<string, string>>;
  /** The answer to "Save this file ...?": `null` until the user answers. Never preselected (owner Q6). */
  saveFile: boolean | null;
}

export const EMPTY_SELECTION: Selection = { ticked: {}, picks: {}, saveFile: null };

export type LookupState = 'none' | 'unresolved' | 'no-match' | 'one' | 'several';

/**
 * How a row's value is chosen: a plain field has none; a lookup has no match, one, or several candidates (FR-11b); a lookup the server sent
 * with no candidate list at all is `unresolved` (never saveable: the widget will not guess a row). A file-proposed lookup is judged the same way.
 */
export function lookupState(change: ProposalChange): LookupState {
  if (change.candidates === null) return change.isLookup ? 'unresolved' : 'none';
  if (change.candidates.length === 0) return 'no-match';
  return change.candidates.length === 1 ? 'one' : 'several';
}

/** True when the row can never be ticked: a lookup with no match, or one the server did not resolve (FR-11b). */
export function isUntickable(change: ProposalChange): boolean {
  const state = lookupState(change);
  return state === 'no-match' || state === 'unresolved';
}

/** A lookup with no candidate cannot be ticked (FR-11b); every other row follows the user's tick, then the server's default. */
export function isTicked(change: ProposalChange, selection: Selection): boolean {
  if (isUntickable(change)) return false;
  return selection.ticked[change.field] ?? change.included;
}

/** The candidate the row will save: the user's pick when it is one of the candidates, or the only candidate; otherwise `null`. */
export function pickedCandidate(change: ProposalChange, selection: Selection): Candidate | null {
  const state = lookupState(change);
  if (state === 'one') return change.candidates?.[0] ?? null;
  if (state !== 'several') return null;
  const id = selection.picks[change.field];
  return change.candidates?.find(c => c.id === cleanGuid(id)) ?? null;
}

/** Why Save is not available now, in the order the card explains them. */
export type SaveBlocker = 'reading' | 'pick' | 'file-question' | 'nothing' | 'unmatched';

/** True while the file job has not reached a terminal stage (FR-03, FR-11d). */
export function isReadingFile(proposal: Proposal): boolean {
  return proposal.stage !== null && !TERMINAL_STAGES.has(proposal.stage);
}

/**
 * FR-11: Save is disabled while the file is still being read (so the user sees every proposal before confirming), until every ticked lookup
 * has exactly one value, until the file question is answered when a file is attached, and when there is nothing to save (no tick and no Yes).
 */
export function saveBlockers(proposal: Proposal, selection: Selection): SaveBlocker[] {
  const blockers: SaveBlocker[] = [];
  if (isReadingFile(proposal)) blockers.push('reading');
  const ticked = proposal.changes.filter(c => isTicked(c, selection));
  if (ticked.some(c => lookupState(c) === 'several' && pickedCandidate(c, selection) === null)) blockers.push('pick');
  const hasFile = proposal.files.length > 0;
  if (hasFile && selection.saveFile === null) blockers.push('file-question');
  if (ticked.length === 0 && !(hasFile && selection.saveFile === true)) {
    // Every row is a lookup nothing matched and there is no file: say why nothing can be ticked, not just "tick one".
    const nothingTickable = proposal.changes.length > 0 && proposal.changes.every(isUntickable);
    blockers.push(nothingTickable && !hasFile ? 'unmatched' : 'nothing');
  }
  return blockers;
}

/** The arguments of one Save press, or `null` when `saveBlockers` is not empty. */
export function buildSaveArguments(
  proposal: Proposal,
  selection: Selection,
  idempotencyKey: string
): Record<string, unknown> | null {
  if (saveBlockers(proposal, selection).length > 0) return null;
  const ticked = proposal.changes.filter(c => isTicked(c, selection));
  const lookupPicks: Record<string, string> = {};
  for (const change of ticked) {
    const candidate = pickedCandidate(change, selection);
    if (candidate) lookupPicks[change.field] = candidate.id;
  }
  return {
    draftId: proposal.draftId,
    action: 'save',
    fields: ticked.map(c => c.field),
    lookupPicks,
    ...(proposal.files.length > 0 ? { saveFile: selection.saveFile === true } : {}),
    idempotencyKey,
  };
}

/** The payload without its key: two presses with the same signature are the same user action (a retry keeps its key). */
export function signatureOf(args: Record<string, unknown>): string {
  const { idempotencyKey: _key, ...rest } = args;
  return JSON.stringify(rest);
}

/** The arguments of Cancel (FR-11c): delete the proposal and write nothing. */
export function buildDiscardArguments(draftId: string, idempotencyKey: string): Record<string, unknown> {
  return { draftId, action: 'discard', idempotencyKey };
}

/** A new idempotency key (`crypto.randomUUID` when present, else a time + random fallback). One per user action. */
export function newIdempotencyKey(): string {
  const c = (globalThis as { crypto?: { randomUUID?: () => string } }).crypto;
  if (c?.randomUUID) return c.randomUUID();
  return `idem-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 12)}`;
}
