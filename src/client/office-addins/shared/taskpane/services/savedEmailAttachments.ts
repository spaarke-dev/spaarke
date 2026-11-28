/**
 * savedEmailAttachments.ts — spaarkeai-word-add-in-r1 task 141.
 *
 * Which of an email's attachments are already saved under its saved `.eml` in Spaarke. The server lists the names of the
 * `.eml`'s child documents the caller may read (`resolve-email-identity` → `savedAttachmentNames`, the same rule as task
 * 138's planner: `sprk_documentname` or `sprk_filename`, case-insensitive). An attachment is saved when its file name is
 * one of those names, compared case-insensitively.
 *
 * `undefined` names mean "not determined" (an older server, or the server's read of the children failed): every
 * attachment is then `unknown`, and the pane makes no claim either way — never "unsaved", which would invite the user to
 * add something that may already be there. An EMPTY list is an answer: nothing is saved yet.
 *
 * Task 141 review: the saved names only ever come from the SERVER's identity answer, never from what the pane sent nor
 * from an add's `attachmentsAdded` (the names it QUEUED: shown `adding` until the add's job finishes and the identity is
 * re-read). An attachment no email save ever creates a document for is `notSaveable`: it is never marked
 * saved, never tickable, and never counts as "unsaved" (see {@link isNeverSavedByTheServer}).
 */

import type { AttachmentInfo } from '@shared/adapters/types';

/**
 * One attachment's saved state. `unknown` = the pane was not told (no saved/unsaved mark). `notSaveable` = no email save
 * creates a document for it (task 141 review): shown as such, never ticked, never counted as unsaved. `adding` = an add
 * the server queued names it and its job has not finished (task 141 review, F2): shown as "Adding…", never ticked, never
 * counted as unsaved, and never "saved" — the server lists it as saved only once its document exists.
 */
export type AttachmentSavedState = 'saved' | 'unsaved' | 'unknown' | 'notSaveable' | 'adding';

/** The comparison key for a file name: case-insensitive, as the server's own rule. */
export function nameKey(name: string): string {
  return name.toLowerCase();
}

/**
 * Task 145: how many saved attachment documents of each name the server lists (`resolve-email-identity` →
 * `savedAttachmentCounts`): one key per name (case-insensitive), the count the response already lists. It accompanies
 * `savedAttachmentNames` and never replaces it. With it the pane can tell two same-name attachments apart by COUNT:
 * all of a name saved (count >= attachments of that name), none (0 / absent), or in between ({@link partialSavedNotes}).
 * `undefined` (an older server, or a read fault) = fall back to the name marks.
 */
export type SavedAttachmentCounts = Readonly<Record<string, number>>;

/** The counts by comparison key; `undefined` when none were sent. Non-numeric or negative entries are ignored. */
function countsByKey(counts: SavedAttachmentCounts | undefined): Map<string, number> | undefined {
  if (!counts) return undefined;
  const byKey = new Map<string, number>();
  for (const [name, count] of Object.entries(counts)) {
    if (typeof count !== 'number' || !Number.isFinite(count) || count < 0) continue;
    const key = nameKey(name);
    byKey.set(key, Math.max(byKey.get(key) ?? 0, Math.floor(count)));
  }
  return byKey;
}

/** How many attachments of each name the open email has (case-insensitive). */
function attachmentTotals(attachments: readonly AttachmentInfo[]): Map<string, number> {
  const totals = new Map<string, number>();
  for (const attachment of attachments) {
    const key = nameKey(attachment.name);
    totals.set(key, (totals.get(key) ?? 0) + 1);
  }
  return totals;
}

// ── The server's attachment noise filter, mirrored (task 141 review) ─────────────────────────────────────────────
// MIRRORS src/server/api/Sprk.Bff.Api/Services/Email/AttachmentFilterService.cs (ShouldFilterAttachment) with the
// defaults of src/server/api/Sprk.Bff.Api/Configuration/EmailProcessingOptions.cs, plus the planner's "can be created"
// rule (EmailAttachmentAddPlanner.CanBeCreated: no content). The pane has no other copy of these rules: change them here
// when the server's change. An environment that overrides those options may save a little more or less than this says;
// the server's own answer (`attachmentsNotSaveable`) is the backstop, and it always wins for a name it reports.

/** `EmailProcessingOptions.BlockedAttachmentExtensions`. */
const SERVER_BLOCKED_EXTENSIONS = ['.exe', '.dll', '.bat', '.ps1', '.vbs', '.js', '.cmd', '.com', '.scr'];
/** `EmailProcessingOptions.CalendarFileExtensions` (`FilterCalendarFiles` = true). */
const SERVER_CALENDAR_EXTENSIONS = ['.ics', '.vcs'];
/** `EmailProcessingOptions.MaxAttachmentSizeMB` = 25. */
const SERVER_MAX_ATTACHMENT_BYTES = 25 * 1024 * 1024;
/** `EmailProcessingOptions.MinImageSizeKB` = 5. */
const SERVER_MIN_IMAGE_BYTES = 5 * 1024;
/** `EmailProcessingOptions.TrackingPixelPatterns` (case-insensitive). */
const SERVER_TRACKING_PIXEL_PATTERNS = [
  /\.gif\?.*tracking/i,
  /pixel\.(gif|png)/i,
  /^spacer\d*\.(gif|png)$/i,
  /beacon\.(gif|png)/i,
  /^1x1\.(gif|png)$/i,
  /tracker\.(gif|png)/i,
  /open\.(gif|png)/i,
];
/** `EmailProcessingOptions.SignatureImagePatterns` (case-insensitive; images only). */
const SERVER_SIGNATURE_IMAGE_PATTERNS = [
  /^image\d{3}\.(png|gif|jpg|jpeg)$/i,
  /^spacer\.(gif|png)$/i,
  /^logo.*\.(png|gif|jpg|jpeg)$/i,
  /^signature.*\.(png|gif|jpg|jpeg)$/i,
];

function extensionOf(name: string): string {
  const dot = name.lastIndexOf('.');
  return dot < 0 ? '' : name.slice(dot).toLowerCase();
}

/**
 * Whether the server would never create a document for this attachment, by the same rules in the same order as
 * `AttachmentFilterService.ShouldFilterAttachment` (see the block comment above): an empty name, a blocked extension, a
 * calendar file, an inline attachment, a file over the size limit, a tracking pixel, or an image that is a signature image
 * or smaller than the minimum; plus an attachment with no content. Such an attachment can never be added, so the pane
 * never offers it and never calls it "unsaved".
 */
export function isNeverSavedByTheServer(attachment: AttachmentInfo): boolean {
  const name = attachment.name ?? '';
  if (name.trim().length === 0) return true;
  const extension = extensionOf(name);
  if (SERVER_BLOCKED_EXTENSIONS.includes(extension)) return true;
  if (SERVER_CALENDAR_EXTENSIONS.includes(extension)) return true;
  if (attachment.isInline) return true;
  if (attachment.size > SERVER_MAX_ATTACHMENT_BYTES) return true;
  if (SERVER_TRACKING_PIXEL_PATTERNS.some(pattern => pattern.test(name))) return true;
  if ((attachment.contentType ?? '').toLowerCase().startsWith('image/')) {
    if (SERVER_SIGNATURE_IMAGE_PATTERNS.some(pattern => pattern.test(name))) return true;
    if (attachment.size < SERVER_MIN_IMAGE_BYTES) return true;
  }
  return attachment.size <= 0;
}

/**
 * Each attachment's saved state, keyed by attachment id. A name the server lists (`savedNames`) is `saved`; otherwise
 * one a queued add names (`addingNames`, the add's `attachmentsAdded` until its job finished) is `adding`. With
 * `savedNames` undefined every other attachment is `unknown`. Otherwise one the server reported it can never save
 * (`notSaveableNames`, an add's `attachmentsNotSaveable`) or that {@link isNeverSavedByTheServer} is `notSaveable`; the
 * rest are `unsaved`.
 *
 * Task 145: with `savedCounts` (the server's per-name counts) a name the counts cover is `saved` only when its count is at
 * least the number of attachments of that name in the email; a smaller count (none, or some but not all) leaves every
 * attachment of that name `unsaved` (tickable) — the server decides by content which one is already saved
 * ({@link partialSavedNotes} says "1 of 2 …"). A name the counts do not mention, or no counts at all, keeps the name rule.
 */
export function classifySavedAttachments(
  attachments: readonly AttachmentInfo[],
  savedNames: readonly string[] | undefined,
  notSaveableNames?: readonly string[],
  addingNames?: readonly string[],
  savedCounts?: SavedAttachmentCounts
): Map<string, AttachmentSavedState> {
  const states = new Map<string, AttachmentSavedState>();
  const saved = new Set((savedNames ?? []).map(nameKey));
  const adding = new Set((addingNames ?? []).map(nameKey));
  const notSaveable = new Set((notSaveableNames ?? []).map(nameKey));
  const counts = savedNames === undefined ? undefined : countsByKey(savedCounts);
  const totals = counts ? attachmentTotals(attachments) : undefined;
  const isSavedName = (key: string): boolean => {
    const count = counts?.get(key);
    return count === undefined ? saved.has(key) : count >= (totals?.get(key) ?? 1);
  };
  for (const attachment of attachments) {
    const key = nameKey(attachment.name);
    states.set(
      attachment.id,
      isSavedName(key)
        ? 'saved'
        : adding.has(key)
          ? 'adding'
          : savedNames === undefined
            ? 'unknown'
            : notSaveable.has(key) || isNeverSavedByTheServer(attachment)
              ? 'notSaveable'
              : 'unsaved'
    );
  }
  return states;
}

/** Task 145: the one-line note for a name only partly saved, e.g. "1 of 2 files named image001.png is already saved". */
export function describePartiallySaved(name: string, savedCount: number, total: number): string {
  return `${savedCount} of ${total} files named ${name} is already saved`;
}

/**
 * Task 145: the note for each name the server lists SOME but not all of (0 < count < attachments of that name), one per
 * name, in the email's order — shown while every attachment of that name stays tickable. A name whose attachments are not
 * tickable now (being added, never saveable) gets none. Empty without counts.
 */
export function partialSavedNotes(
  attachments: readonly AttachmentInfo[],
  states: ReadonlyMap<string, AttachmentSavedState>,
  savedCounts: SavedAttachmentCounts | undefined
): string[] {
  const counts = countsByKey(savedCounts);
  if (!counts) return [];
  const totals = attachmentTotals(attachments);
  const notes: string[] = [];
  const noted = new Set<string>();
  for (const attachment of attachments) {
    const key = nameKey(attachment.name);
    if (noted.has(key)) continue;
    const count = counts.get(key);
    const total = totals.get(key) ?? 0;
    if (count === undefined || count <= 0 || count >= total) continue;
    if (!attachments.some(a => nameKey(a.name) === key && states.get(a.id) === 'unsaved')) continue;
    noted.add(key);
    notes.push(describePartiallySaved(attachment.name, count, total));
  }
  return notes;
}

/**
 * Task 145: of the names an add queued, those the server's answer shows as ADDED. By name alone a name already saved once
 * looks added even when the new copy was never made, so with the counts from before and after the add a name is added only
 * when its count GREW. Without both counts it is the name rule: listed = added.
 */
export function namesAdded(
  names: readonly string[],
  serverNames: readonly string[],
  countsBefore: SavedAttachmentCounts | undefined,
  countsAfter: SavedAttachmentCounts | undefined
): string[] {
  const before = countsByKey(countsBefore);
  const after = countsByKey(countsAfter);
  const listed = new Set(serverNames.map(nameKey));
  return names.filter(name => {
    const key = nameKey(name);
    return before && after ? (after.get(key) ?? 0) > (before.get(key) ?? 0) : listed.has(key);
  });
}

/** Task 145: how many of `settledNames` {@link namesAdded} does not list. */
export function countNotAdded(
  settledNames: readonly string[],
  serverNames: readonly string[],
  countsBefore: SavedAttachmentCounts | undefined,
  countsAfter: SavedAttachmentCounts | undefined
): number {
  return settledNames.length - namesAdded(settledNames, serverNames, countsBefore, countsAfter).length;
}

/**
 * Task 145: the names (lower case) of the open email's attachments marked `saved` by {@link classifySavedAttachments} with
 * these counts — a name only partly saved is NOT among them, so an add of its other copy still shows "Adding…".
 */
export function fullySavedNames(
  attachments: readonly AttachmentInfo[],
  savedNames: readonly string[] | undefined,
  savedCounts: SavedAttachmentCounts | undefined
): string[] {
  const states = classifySavedAttachments(attachments, savedNames, undefined, undefined, savedCounts);
  return [...new Set(attachments.filter(a => states.get(a.id) === 'saved').map(a => nameKey(a.name)))];
}

/** True when any attachment is known to be unsaved. `unknown`, `notSaveable` and `adding` never count. */
export function hasUnsavedAttachments(states: ReadonlyMap<string, AttachmentSavedState>): boolean {
  for (const state of states.values()) {
    if (state === 'unsaved') return true;
  }
  return false;
}

/**
 * The saved names after an add: `prior` plus `added`, without a case-insensitive duplicate. `prior` undefined (not
 * determined) stays undetermined: knowing some names were added says nothing about the others.
 */
export function mergeSavedAttachmentNames(
  prior: readonly string[] | undefined,
  added: readonly string[]
): string[] | undefined {
  if (prior === undefined) return undefined;
  const merged: string[] = [];
  const seen = new Set<string>();
  for (const name of [...prior, ...added]) {
    const key = nameKey(name);
    if (seen.has(key)) continue;
    seen.add(key);
    merged.push(name);
  }
  return merged;
}

/** `names` without any that appear in `excluded` (case-insensitive). */
export function withoutNames(names: readonly string[], excluded: readonly string[] | undefined): string[] {
  if (!excluded || excluded.length === 0) return [...names];
  const drop = new Set(excluded.map(nameKey));
  return names.filter(name => !drop.has(nameKey(name)));
}
