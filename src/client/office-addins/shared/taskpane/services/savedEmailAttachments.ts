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

/**
 * Task 157c (S17): one saved attachment document the server lists (`resolve-email-identity` → `savedAttachmentFiles`): its
 * name (the `savedAttachmentCounts` key) and its size in bytes (`sprk_filesize`), absent when the document records none.
 * The server lists only documents the caller may Read, so an unreadable one is never here and never skips a save.
 */
export interface SavedAttachmentFile {
  name: string;
  size?: number;
}

/**
 * Task 157c (S17): the attachments whose saved state the SIZES decide — `true` saved, `false` not — by attachment id. A file
 * attachment is decided when the server lists its name and EVERY listed entry of that name carries a size: it is saved when
 * a listed entry has its size, matched one-to-one (two attachments of one size need two entries). A name with an entry
 * without a size, a name not listed, an attached Outlook item (its stored `.eml` / `.ics` is not Outlook's size) and a
 * cloud link are not decided here: the name rule (names, then counts) applies, as before. Fix round 1 (D-R3): the size
 * compared is the attachment's measured content length; an attachment not measured is not decided here either.
 */
function sizeDecidedSaved(
  attachments: readonly AttachmentInfo[],
  savedFiles: readonly SavedAttachmentFile[] | undefined,
  contentLengths: ReadonlyMap<string, number> | undefined
): Map<string, boolean> {
  const decided = new Map<string, boolean>();
  if (!contentLengths || contentLengths.size === 0) return decided;
  const pools = sizedPools(savedFiles);
  for (const attachment of attachments) {
    if (!isSizeComparable(attachment)) continue;
    const pool = pools.get(nameKey(attachment.name));
    // Fix round 1 (D-R3): the attachment's DECODED content length, never Outlook's `size` (the Exchange attachment size,
    // with property overhead, is not the stored `sprk_filesize`). Not measured (not read yet, or the read failed) → the
    // name rule decides, as before.
    const length = contentLengths.get(attachment.id);
    if (!pool || length === undefined) continue;
    const match = pool.indexOf(length);
    if (match >= 0) pool.splice(match, 1);
    decided.set(attachment.id, match >= 0);
  }
  return decided;
}

/** Per name key, the listed sizes — only for a name whose EVERY listed entry carries a size. */
function sizedPools(savedFiles: readonly SavedAttachmentFile[] | undefined): Map<string, number[]> {
  const sizesByKey = new Map<string, Array<number | undefined>>();
  for (const file of savedFiles ?? []) {
    const key = nameKey(file.name);
    const sizes = sizesByKey.get(key) ?? [];
    sizes.push(typeof file.size === 'number' && Number.isFinite(file.size) ? file.size : undefined);
    sizesByKey.set(key, sizes);
  }
  const pools = new Map<string, number[]>();
  for (const [key, sizes] of sizesByKey) {
    if (sizes.every((size): size is number => size !== undefined)) pools.set(key, [...sizes] as number[]);
  }
  return pools;
}

/** A file attachment (not an attached Outlook item, whose stored `.eml` / `.ics` is not its content, nor a cloud link). */
function isSizeComparable(attachment: AttachmentInfo): boolean {
  return attachment.attachmentType !== 'item' && attachment.attachmentType !== 'cloud';
}

/**
 * Task 157 fix round 1 (D-R3): the attachments whose content the pane reads to compare its length with the stored size —
 * ONLY file attachments whose name matches a listed entry and every listed entry of that name has a size. Never one with
 * no name match (its content is never read for this).
 */
export function attachmentsToMeasure(
  attachments: readonly AttachmentInfo[],
  savedFiles: readonly SavedAttachmentFile[] | undefined
): AttachmentInfo[] {
  const pools = sizedPools(savedFiles);
  return attachments.filter(attachment => isSizeComparable(attachment) && pools.has(nameKey(attachment.name)));
}

/** Fix round 1 (D-R3): the number of bytes a base64 string decodes to, or `undefined` when it is not base64. */
export function decodedBase64Length(base64: string): number | undefined {
  const text = base64.replace(/\s+/g, '');
  if (text.length % 4 !== 0 || !/^[A-Za-z0-9+/]*={0,2}$/.test(text)) return undefined;
  const padding = text.endsWith('==') ? 2 : text.endsWith('=') ? 1 : 0;
  return (text.length / 4) * 3 - padding;
}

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

/**
 * Task 145: the file names the server may hold a document for this attachment under. A file attachment is stored under its
 * own name. An attached Outlook item is converted when it is read (`toStoredAttachment` in emailContentCapture): its stored
 * name is `{name}.eml` (an email) or `{name}.ics` (a calendar item), so — the format is not known until the item is read —
 * both are candidates, `.eml` first (the default). A name that already ends in `.eml` / `.ics` is its own only candidate.
 * Every comparison with a name the SERVER lists (saved, adding, not saveable, counts) goes through these.
 */
export function storedNameCandidates(attachment: Pick<AttachmentInfo, 'name' | 'attachmentType'>): string[] {
  const name = attachment.name;
  if (attachment.attachmentType !== 'item') return [name];
  const lower = name.toLowerCase();
  if (lower.endsWith('.eml') || lower.endsWith('.ics')) return [name];
  return [`${name}.eml`, `${name}.ics`];
}

/** The key two attachments share when they are stored under the same name: the first candidate, case-insensitive. */
export function storedNameKey(attachment: Pick<AttachmentInfo, 'name' | 'attachmentType'>): string {
  return nameKey(storedNameCandidates(attachment)[0] ?? attachment.name);
}

/**
 * The name an add sends for this attachment: the candidate the server already lists as saved (another copy of the same
 * name is saved), otherwise the first candidate — `{name}.eml` for an item, as `toStoredAttachment` does when it has no
 * format. A file attachment: its own name.
 */
export function storedNameOf(
  attachment: Pick<AttachmentInfo, 'name' | 'attachmentType'>,
  savedNames: readonly string[] | undefined
): string {
  const candidates = storedNameCandidates(attachment);
  const saved = new Set((savedNames ?? []).map(nameKey));
  return candidates.find(candidate => saved.has(nameKey(candidate))) ?? candidates[0] ?? attachment.name;
}

/**
 * Task 145 review (P2): whether this attachment can ever be one of the documents the server's per-name count counts: an
 * attachment the server never saves ({@link isNeverSavedByTheServer}: inline, filtered, no content) or that the pane cannot
 * carry (a cloud link: it is skipped on every email save, `emailContentCapture`) is not. The count N a name's saved count K
 * is compared with is over the countable attachments only; otherwise K could never reach N and "1 of 2 files named x is
 * already saved" and the saved bar's warning would never clear. (The add's "send a hash when the name repeats" rule is a
 * different, wider question and stays over every attachment of the email — see `selectAddAttachments`.)
 */
function countsTowardSaved(attachment: AttachmentInfo): boolean {
  return attachment.attachmentType !== 'cloud' && !isNeverSavedByTheServer(attachment);
}

/**
 * The attachments of the open email grouped by {@link storedNameKey}: how many the server can save ({@link countsTowardSaved}),
 * the first of those's name, and every key they may be stored under.
 */
function attachmentGroups(
  attachments: readonly AttachmentInfo[]
): Map<string, { total: number; name: string; candidateKeys: Set<string> }> {
  const groups = new Map<string, { total: number; name: string; candidateKeys: Set<string> }>();
  for (const attachment of attachments) {
    const key = storedNameKey(attachment);
    const group = groups.get(key) ?? { total: 0, name: attachment.name, candidateKeys: new Set<string>() };
    if (countsTowardSaved(attachment)) {
      if (group.total === 0) group.name = attachment.name;
      group.total += 1;
    }
    for (const candidate of storedNameCandidates(attachment)) group.candidateKeys.add(nameKey(candidate));
    groups.set(key, group);
  }
  return groups;
}

/** The server's count for a group: the sum over its candidate keys the counts list; `undefined` when none is listed. */
function groupCount(counts: Map<string, number> | undefined, candidateKeys: ReadonlySet<string>): number | undefined {
  if (!counts) return undefined;
  let total: number | undefined;
  for (const key of candidateKeys) {
    const count = counts.get(key);
    if (count !== undefined) total = (total ?? 0) + count;
  }
  return total;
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
 *
 * Task 157c (S17): with `savedFiles` (the server's `savedAttachmentFiles`) a file attachment whose name is listed WITH sizes
 * is `saved` only when a listed entry has the same size (same name, other size → a different file → not saved); see
 * {@link sizeDecidedSaved} for what the sizes do not decide (then the name rule above applies). Fix round 1 (D-R3): the
 * size compared is `contentLengths` (the attachment's decoded content length, by id, read for {@link attachmentsToMeasure}
 * only); an attachment without one keeps the name rule.
 */
export function classifySavedAttachments(
  attachments: readonly AttachmentInfo[],
  savedNames: readonly string[] | undefined,
  notSaveableNames?: readonly string[],
  addingNames?: readonly string[],
  savedCounts?: SavedAttachmentCounts,
  savedFiles?: readonly SavedAttachmentFile[],
  contentLengths?: ReadonlyMap<string, number>
): Map<string, AttachmentSavedState> {
  const states = new Map<string, AttachmentSavedState>();
  const saved = new Set((savedNames ?? []).map(nameKey));
  const adding = new Set((addingNames ?? []).map(nameKey));
  const notSaveable = new Set((notSaveableNames ?? []).map(nameKey));
  const counts = savedNames === undefined ? undefined : countsByKey(savedCounts);
  const groups = counts ? attachmentGroups(attachments) : undefined;
  // An attachment matches a server list through its stored-name candidates (an attached item is stored as `.eml` / `.ics`).
  const listed = (names: ReadonlySet<string>, attachment: AttachmentInfo): boolean =>
    storedNameCandidates(attachment).some(candidate => names.has(nameKey(candidate)));
  const bySize =
    savedNames === undefined ? new Map<string, boolean>() : sizeDecidedSaved(attachments, savedFiles, contentLengths);
  const isSaved = (attachment: AttachmentInfo): boolean => {
    const sized = bySize.get(attachment.id);
    if (sized !== undefined) return sized;
    const group = groups?.get(storedNameKey(attachment));
    const count = group ? groupCount(counts, group.candidateKeys) : undefined;
    if (count === undefined) return listed(saved, attachment);
    // Task 145 review (P2): the counts speak for the attachments the server can save; one it never saves is not "saved".
    return countsTowardSaved(attachment) && count >= (group?.total ?? 1);
  };
  for (const attachment of attachments) {
    states.set(
      attachment.id,
      // Task 145 review: a cloud link is never saved by any path (the pane skips it on every save), so once the saved
      // names are known it is `notSaveable` — never "saved", never "unsaved" (no warning), whatever its name matches.
      savedNames !== undefined && attachment.attachmentType === 'cloud'
        ? 'notSaveable'
        : isSaved(attachment)
          ? 'saved'
          : listed(adding, attachment)
            ? 'adding'
            : savedNames === undefined
              ? 'unknown'
              : listed(notSaveable, attachment) || isNeverSavedByTheServer(attachment)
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
  const groups = attachmentGroups(attachments);
  const notes: string[] = [];
  const noted = new Set<string>();
  for (const attachment of attachments) {
    const key = storedNameKey(attachment);
    if (noted.has(key)) continue;
    const group = groups.get(key);
    const count = group ? groupCount(counts, group.candidateKeys) : undefined;
    const total = group?.total ?? 0;
    if (count === undefined || count <= 0 || count >= total) continue;
    if (!attachments.some(a => storedNameKey(a) === key && countsTowardSaved(a) && states.get(a.id) === 'unsaved'))
      continue;
    noted.add(key);
    notes.push(describePartiallySaved(group?.name ?? attachment.name, count, total));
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
  return [
    ...new Set(
      attachments.filter(a => states.get(a.id) === 'saved').flatMap(a => storedNameCandidates(a).map(nameKey))
    ),
  ];
}

// ── Task 151: right after an email save, and why an attachment is unsaved ──────────────────────────────────────────
// The email save's job reads Completed before the upload-finalization worker creates the attachment documents, so the
// identity re-read right after the save can list none of them. The attachments the save SENT therefore show "Adding…"
// (the `adding` state) until the server lists them, re-reading every SAVED_ATTACHMENTS_REREAD_INTERVAL_MS up to
// SAVED_ATTACHMENTS_MAX_REREADS reads (the first one, right after the save, included); one still not listed then is
// `unsaved`, with the reason "not added after the email was saved". Never "saved" without the server's list.

/** Task 151: the wait between two identity re-reads while a first save's attachments are not listed yet. */
export const SAVED_ATTACHMENTS_REREAD_INTERVAL_MS = 3_000;
/** Task 151: how many identity re-reads (the one right after the save included) wait for a first save's attachments. */
export const SAVED_ATTACHMENTS_MAX_REREADS = 10;
/**
 * Task 151 review: how long one such re-read may stay unsettled before the pane gives it up and counts it as a read (a
 * retry that does nothing, or one asked for while the identity was already being checked, never settles). The bound
 * then still ends the wait; a read given up says nothing, so nothing becomes saved by it.
 */
export const SAVED_ATTACHMENTS_REREAD_BACKSTOP_MS = 2 * SAVED_ATTACHMENTS_REREAD_INTERVAL_MS;

/**
 * Task 151: of the attachments an email save sent (`sentIds`), the ids the server does not list yet. Saved names not known
 * (`undefined`) = none is listed. With the server's per-name counts (task 145) a name is listed for the sent attachments
 * of that name once its count reaches how many of them were sent; without counts, once the name is listed.
 */
export function sentAttachmentsNotYetListed(
  attachments: readonly AttachmentInfo[],
  sentIds: readonly string[],
  savedNames: readonly string[] | undefined,
  savedCounts?: SavedAttachmentCounts
): string[] {
  const sent = attachments.filter(attachment => sentIds.includes(attachment.id));
  if (savedNames === undefined) return sent.map(attachment => attachment.id);
  const saved = new Set(savedNames.map(nameKey));
  const counts = countsByKey(savedCounts);
  const sentPerName = new Map<string, number>();
  for (const attachment of sent) {
    const key = storedNameKey(attachment);
    sentPerName.set(key, (sentPerName.get(key) ?? 0) + 1);
  }
  return sent
    .filter(attachment => {
      const candidateKeys = new Set(storedNameCandidates(attachment).map(nameKey));
      const count = groupCount(counts, candidateKeys);
      if (count !== undefined) return count < (sentPerName.get(storedNameKey(attachment)) ?? 1);
      return ![...candidateKeys].some(key => saved.has(key));
    })
    .map(attachment => attachment.id);
}

/**
 * Task 151: why an attachment is unsaved. `notStored` = an add found the stored email does not hold it
 * (`attachmentsNotStored`); `notSelected` = this pane saved the email without it ticked; `notAdded` = this pane's save
 * sent it and the server did not list it (by the bound above); `notSavedWithEmail` = known only from a later open.
 * Never "already in Spaarke": the email save does no content dedup on its attachments (task 143's check runs only on
 * the attachments-only save).
 */
export type UnsavedAttachmentReason = 'notSelected' | 'notAdded' | 'notStored' | 'notSavedWithEmail';

/** Task 151: the unsaved attachments that share one reason, by name, in the email's order. */
export interface UnsavedAttachmentGroup {
  reason: UnsavedAttachmentReason;
  names: string[];
}

const UNSAVED_REASON_ORDER: readonly UnsavedAttachmentReason[] = [
  'notSelected',
  'notAdded',
  'notStored',
  'notSavedWithEmail',
];

/**
 * Task 151: the `unsaved` attachments (by {@link classifySavedAttachments}) grouped by reason, in a fixed order.
 * `tickedAtSave` = the ids ticked when THIS pane saved the email (undefined: the pane did not save it this session);
 * `notStoredNames` = an add's `attachmentsNotStored`.
 */
export function unsavedAttachmentReasons(
  attachments: readonly AttachmentInfo[],
  states: ReadonlyMap<string, AttachmentSavedState>,
  tickedAtSave: readonly string[] | undefined,
  notStoredNames: readonly string[] | undefined
): UnsavedAttachmentGroup[] {
  const notStored = new Set((notStoredNames ?? []).map(nameKey));
  const ticked = tickedAtSave ? new Set(tickedAtSave) : undefined;
  const byReason = new Map<UnsavedAttachmentReason, string[]>();
  for (const attachment of attachments) {
    if (states.get(attachment.id) !== 'unsaved') continue;
    const reason: UnsavedAttachmentReason = storedNameCandidates(attachment).some(c => notStored.has(nameKey(c)))
      ? 'notStored'
      : ticked === undefined
        ? 'notSavedWithEmail'
        : ticked.has(attachment.id)
          ? 'notAdded'
          : 'notSelected';
    const names = byReason.get(reason) ?? [];
    if (!names.includes(attachment.name)) names.push(attachment.name);
    byReason.set(reason, names);
  }
  return UNSAVED_REASON_ORDER.filter(reason => byReason.has(reason)).map(reason => ({
    reason,
    names: byReason.get(reason) ?? [],
  }));
}

const UNSAVED_REASON_TEXT: Readonly<Record<UnsavedAttachmentReason, string>> = {
  notSelected: 'Not selected when the email was saved',
  notAdded: 'Not added after the email was saved',
  notStored: 'Could not be stored with this email',
  notSavedWithEmail: 'Not saved with this email',
};

/**
 * Task 151 (owner 2026-12-03): the "Unsaved attachments" warning's lines, one per reason: the reason, the files and the
 * next step. `canAdd` = the saved email's attachments section offers Save-to-add here; otherwise (and always for one
 * the stored email does not hold) there is no next step, and the line says the file cannot be added from here (task 164).
 */
export function describeUnsavedAttachments(groups: readonly UnsavedAttachmentGroup[], canAdd: boolean): string[] {
  return groups.map(({ reason, names }) => {
    const one = names.length === 1;
    const nextStep =
      canAdd && reason !== 'notStored'
        ? one
          ? 'Tick it below and select Save to add it.'
          : 'Tick them below and select Save to add them.'
        : `${one ? 'It' : 'They'} can't be added from here.`;
    return `${UNSAVED_REASON_TEXT[reason]}: ${names.join(', ')}. ${nextStep}`;
  });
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
