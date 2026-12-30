// -----------------------------------------------------------------------------
// composeDraftStore.ts — FR-03 (spaarkeai-compose-r7, task 040)
//                        FR-S09 item 8 (spaarkeai-compose-r8, task 016)
// -----------------------------------------------------------------------------
// The CLIENT-ONLY local draft store for draft-safe autosave. Persists a dirty
// Compose document's editor HTML to localStorage so unsaved work survives a
// crash / tab-close / navigation, and rehydrates it on reopen.
//
// BOUNDARY (NFR-03, the escalation trigger for task 040): this store NEVER writes
// to the BFF and NEVER creates an SPE version. Autosave = localStorage only; the
// SPE version is appended EXCLUSIVELY by an explicit Save (`triggerSave` →
// create-on-save / replace). The draft path and the server-save path are fully
// separate — this module imports nothing network-related and calls no fetch.
//
// KEY: the task-010 stable logical id (`getComposeLogicalIdentity` = first non-empty
// of `sprkDocumentId ?? speDriveItemId ?? composeLogicalId`). This is the SAME key
// the FR-07 client-dedup path and the `composeIdentity.ts` list of a tab's drafts use —
// so a re-mount / reload rehydrates the correct draft rather than orphaning it. Do
// NOT derive a second key here.
//
// STORAGE MODEL — ONE SLOT PER PERSON AND DOCUMENT: `spaarke.compose.draftContent:{logicalId}` in `personalStorage`, so
// two open documents never overwrite each other's draft. Drafts are kept per person; while the person is not known, none is kept. The
// `MAX_RETAINED_DRAFTS` most recent drafts of the person are kept, and every draft an editor of this window has noted, read or
// written. Older ones are pruned after a write. When the storage is full, nothing is removed and the new text is not written.
// A draft under a key that names no person is not shown to anyone, and is removed after `UNNAMED_DRAFT_TTL_MS`.
//
// localStorage (not sessionStorage) so recovery survives a tab CLOSE + reopen, not
// only an in-tab reload — matching the owner's "never lose work on crash/close/nav"
// priority. Device-switch loss is an accepted client-only limitation (spec Owner
// Clarifications).
//
// The save-state indicator + `beforeunload` guard + the "no autosave" invariant
// comment/test flip are task 041, NOT here — this task is the store + recovery only.
// -----------------------------------------------------------------------------

import { personalKey, personalStorage, type PersonalStorage } from '@spaarke/ui-components';

/** Prefix for the per-document draft slots. The suffix is the task-010 logical id. */
const DRAFT_KEY_PREFIX = 'spaarke.compose.draftContent:';

/**
 * How many per-document drafts to retain. Older entries are pruned on write, oldest
 * first, so the store stays bounded without documents colliding with each other.
 */
export const MAX_RETAINED_DRAFTS = 50;

/** How long a draft that names no person stays, from its date or, without one, from when it was first seen here. */
export const UNNAMED_DRAFT_TTL_MS = 30 * 24 * 60 * 60 * 1000;

/** The logical ids that editors of this window work with: these drafts stay, whatever their number. */
const idsOfThisWindow = new Set<string>();

export const isDraftOfThisWindow = (logicalId: string): boolean => idsOfThisWindow.has(logicalId);

export function markDraftOfThisWindow(logicalId: string): void {
  idsOfThisWindow.add(logicalId);
}

/** Prefix for the marks of drafts that were saved as a document. The suffix is the logical id of the draft. */
const SAVED_KEY_PREFIX = 'spaarke.compose.savedDraft:';

/** The document a draft was saved as. */
export interface SavedComposeDraft {
  documentId?: string;
  fileName?: string;
}

/** The per-document key for `logicalId` in the person's storage. */
export function composeDraftKey(logicalId: string): string {
  return `${DRAFT_KEY_PREFIX}${logicalId}`;
}

/** A persisted draft: the editor HTML plus the identity + metadata needed to recover it. */
export interface ComposeDraftEntry {
  /** The task-010 logical id this draft belongs to (the recovery match key). */
  logicalId: string;
  /** The editor HTML snapshot (TipTap `editor.getHTML()`). */
  html: string;
  /** The document name at draft time (seeds the recovered mount + name-on-save). */
  fileName?: string;
  /** ISO timestamp of when this draft was written (recency for the 041 recover-vs-server guard). */
  savedAt: string;
}

/** Parse + validate a stored slot. Returns null on anything unexpected — never throws. */
function parseEntry(raw: string | null, expectedLogicalId: string): ComposeDraftEntry | null {
  if (!raw) return null;
  try {
    const parsed = JSON.parse(raw) as Partial<ComposeDraftEntry> | null;
    if (!parsed || parsed.logicalId !== expectedLogicalId || typeof parsed.html !== 'string') return null;
    return {
      logicalId: expectedLogicalId,
      html: parsed.html,
      fileName: typeof parsed.fileName === 'string' ? parsed.fileName : undefined,
      savedAt: typeof parsed.savedAt === 'string' ? parsed.savedAt : '',
    };
  } catch {
    return null;
  }
}

/** The person's draft keys. Never throws. */
function draftKeys(s: PersonalStorage): string[] {
  try {
    return s.keys().filter(key => key.startsWith(DRAFT_KEY_PREFIX));
  } catch {
    // Enumeration can throw in blocked contexts — treat as "nothing to prune".
    return [];
  }
}

/**
 * Keep the {@link MAX_RETAINED_DRAFTS} most recently written drafts and those of this window, and drop the rest.
 *
 * Entries with an unparseable or missing `savedAt` sort oldest, so corrupt slots are the
 * first thing evicted. Best-effort throughout: a prune failure must never cost the caller
 * the draft it just wrote.
 */
function pruneOldDrafts(s: PersonalStorage): void {
  try {
    const keys = draftKeys(s);
    if (keys.length <= MAX_RETAINED_DRAFTS) return;

    const scored = keys.map(key => {
      let savedAt = 0;
      try {
        const parsed = JSON.parse(s.getItem(key) ?? 'null') as { savedAt?: unknown } | null;
        if (typeof parsed?.savedAt === 'string') {
          const t = Date.parse(parsed.savedAt);
          if (!Number.isNaN(t)) savedAt = t;
        }
      } catch {
        // Unparseable → savedAt 0 → evicted first.
      }
      return { key, savedAt };
    });

    scored.sort((a, b) => b.savedAt - a.savedAt);
    for (const { key } of scored.slice(MAX_RETAINED_DRAFTS)) {
      if (!idsOfThisWindow.has(key.slice(DRAFT_KEY_PREFIX.length))) s.removeItem(key);
    }
  } catch {
    // best-effort
  }
}

/** The key of a draft that names no person: a slot per document, or the one slot for all of them. */
const isUnnamedDraftKey = (key: string): boolean =>
  key === DRAFT_KEY_PREFIX.slice(0, -1) || (key.startsWith(DRAFT_KEY_PREFIX) && !key.includes(personalKey('', '')));

function parseObject(raw: string | null): Record<string, unknown> | null {
  try {
    const parsed = JSON.parse(raw ?? 'null') as unknown;
    return parsed !== null && typeof parsed === 'object' ? (parsed as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

/** Remove the drafts that name no person and are older than {@link UNNAMED_DRAFT_TTL_MS}. One without a date gets today's. */
function pruneUnnamedDrafts(now: number): void {
  try {
    for (const key of Object.keys(window.localStorage).filter(isUnnamedDraftKey)) {
      const raw = window.localStorage.getItem(key);
      const entry = parseObject(raw) ?? { html: raw };
      const savedAt = typeof entry.savedAt === 'string' ? Date.parse(entry.savedAt) : NaN;
      if (Number.isNaN(savedAt)) {
        window.localStorage.setItem(key, JSON.stringify({ ...entry, savedAt: new Date(now).toISOString() }));
      } else if (now - savedAt > UNNAMED_DRAFT_TTL_MS) window.localStorage.removeItem(key);
    }
  } catch {
    // best-effort
  }
}

/**
 * Best-effort persist of a dirty draft's content for `logicalId`. Never throws (quota /
 * disabled storage degrade to "no draft found" on recovery).
 *
 * Writes this document's OWN slot — a concurrent Compose document's draft is untouched
 * (FR-S09 item 8).
 */
export function saveComposeDraft(logicalId: string, html: string, fileName?: string): void {
  const s = personalStorage();
  if (!s || !logicalId) return;
  markDraftOfThisWindow(logicalId);
  try {
    const entry: ComposeDraftEntry = {
      logicalId,
      html,
      fileName,
      savedAt: new Date().toISOString(),
    };
    s.setItem(composeDraftKey(logicalId), JSON.stringify(entry));
    s.removeItem(SAVED_KEY_PREFIX + logicalId);

    pruneOldDrafts(s);
    pruneUnnamedDrafts(Date.now());
  } catch {
    // quota / disabled / serialization — best-effort only.
  }
}

/** Read the signed-in person's draft for `logicalId`. Returns null if none / mismatch / unparseable. */
export function getComposeDraft(logicalId: string): ComposeDraftEntry | null {
  const s = personalStorage();
  if (!s || !logicalId) return null;
  markDraftOfThisWindow(logicalId);
  try {
    return parseEntry(s.getItem(composeDraftKey(logicalId)), logicalId);
  } catch {
    return null;
  }
}

/** The signed-in person has a stored draft for `logicalId`. */
export function hasComposeDraft(logicalId: string): boolean {
  try {
    return !!personalStorage()?.getItem(composeDraftKey(logicalId));
  } catch {
    return false;
  }
}

/**
 * Take away a draft whose text was saved as the document `saved`, and leave a mark: another window can still show that text. The
 * mark is written first, because the other window looks when the draft goes. The newest {@link MAX_RETAINED_DRAFTS} marks are kept,
 * and one goes when a text is written under its id again. Never throws.
 */
export function endSavedComposeDraft(logicalId: string, saved: SavedComposeDraft): void {
  const s = personalStorage();
  if (!s || !logicalId) return;
  try {
    s.setItem(SAVED_KEY_PREFIX + logicalId, JSON.stringify({ ...saved, savedAt: Date.now() }));
    const marks = s.keys().filter(key => key.startsWith(SAVED_KEY_PREFIX));
    const savedAt = (key: string): number => Number(parseObject(s.getItem(key))?.savedAt) || 0;
    marks.sort((a, b) => savedAt(b) - savedAt(a));
    for (const key of marks.slice(MAX_RETAINED_DRAFTS)) s.removeItem(key);
    // eslint-disable-next-line no-restricted-syntax -- the storage can be full: without the mark the other window keeps its text
  } catch {
    // best-effort
  }
  clearComposeDraft(logicalId);
}

/** The document that the draft `logicalId` was saved as, or null when there is no mark of that. */
export function savedComposeDraft(logicalId: string): SavedComposeDraft | null {
  try {
    const mark = parseObject(personalStorage()?.getItem(SAVED_KEY_PREFIX + logicalId) ?? null);
    if (!mark) return null;
    const textOf = (value: unknown): string | undefined => (typeof value === 'string' ? value : undefined);
    return { documentId: textOf(mark.documentId), fileName: textOf(mark.fileName) };
  } catch {
    return null;
  }
}

/**
 * Clear a draft. Called on explicit-Save success so a promoted document is never
 * mis-recovered as an unsaved blank draft.
 *
 * With `logicalId`: clears that document's slot — an unrelated document's draft is left intact. With no id:
 * clears every draft slot of the person (the deliberate "forget all local drafts" action). Never throws.
 */
export function clearComposeDraft(logicalId?: string): void {
  const s = personalStorage();
  if (!s) return;
  try {
    if (logicalId) {
      s.removeItem(composeDraftKey(logicalId));
      return;
    }
    for (const key of draftKeys(s)) s.removeItem(key);
  } catch {
    // best-effort
  }
}
