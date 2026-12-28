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
//
// localStorage (not sessionStorage) so recovery survives a tab CLOSE + reopen, not
// only an in-tab reload — matching the owner's "never lose work on crash/close/nav"
// priority. Device-switch loss is an accepted client-only limitation (spec Owner
// Clarifications).
//
// The save-state indicator + `beforeunload` guard + the "no autosave" invariant
// comment/test flip are task 041, NOT here — this task is the store + recovery only.
// -----------------------------------------------------------------------------

import { personalStorage, type PersonalStorage } from '@spaarke/ui-components';

/** Prefix for the per-document draft slots. The suffix is the task-010 logical id. */
const DRAFT_KEY_PREFIX = 'spaarke.compose.draftContent:';

/**
 * How many per-document drafts to retain. Older entries are pruned on write, oldest
 * first, so the store stays bounded without documents colliding with each other.
 */
export const MAX_RETAINED_DRAFTS = 50;

/** The logical ids that editors of this window work with: these drafts stay, whatever their number. */
const idsOfThisWindow = new Set<string>();

export const isDraftOfThisWindow = (logicalId: string): boolean => idsOfThisWindow.has(logicalId);

export function markDraftOfThisWindow(logicalId: string): void {
  idsOfThisWindow.add(logicalId);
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

    pruneOldDrafts(s);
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
