// -----------------------------------------------------------------------------
// composeIdentity.ts — FR-07(b) (spaarkeai-compose-r7, task 010)
// -----------------------------------------------------------------------------
// The non-rotating **logical document id** for an unsaved Compose document, and its
// client-only persistence.
//
// PROBLEM (pre-R7): no id survives a widget re-mount / page reload for an unsaved doc.
//   - `transientKey` is minted fresh at every transient/draft mount door and never persisted.
//   - `speDriveItemId` is reset to '' on transient mounts.
//   - `sprkDocumentId` exists only AFTER first-Save promotion.
// So a re-mount rotates identity → FR-03 draft recovery orphans drafts and FR-07 client
// dedup has no stable key.
//
// SOLUTION: mint a `composeLogicalId` ONCE per logical document, note it for the tab
// in client storage, and rehydrate it on the recovery path. This id is
// the SHARED key for the FR-03 draft-recovery store (task 040) and the FR-07 client dedup
// path (task 011). It is CLIENT-ONLY — it never reaches the server save/version contract
// (ADR-049 unchanged; NFR-03).
//
// STORAGE — one list per person (`personalStorage`) of the drafts started in each tab: the tab, the logical id, and what the
// tab was opened with (`composeSeedKey`). A tab gets back the draft that was started from what it is opened with now; any other
// draft of the tab stays in the list and is offered to the person (`draftsOfTab`). The tab
// comes from `composeDraftTab.ts`: a host with tabs names the tab, and the list is in localStorage, so the draft is found again
// after the browser was closed. A host without tabs has one editor per page: its list is in sessionStorage, so the draft is
// found again in the same browser tab. While the person is not known, nothing is kept.
// Device-switch loss is an accepted client-only limitation (spec Owner Clarifications).
// -----------------------------------------------------------------------------

import { personalStorage, type PersonalStorage } from '@spaarke/ui-components';
import { NO_DRAFT_TAB } from '../context/composeDraftTab';
import {
  MAX_RETAINED_DRAFTS,
  composeDraftKey,
  getComposeDraft,
  hasComposeDraft,
  isDraftOfThisWindow,
  markDraftOfThisWindow,
  type ComposeDraftEntry,
} from './composeDraftStore';

/** Storage key of the list of drafts started in each tab. */
export const COMPOSE_ACTIVE_DRAFT_ID_KEY = 'spaarke.compose.activeDraftId';

/** The browser's storage key `key` belongs to an unsaved draft: to its text, or to the list of drafts. */
export const isDraftStorageKey = (key: string): boolean =>
  key.startsWith(composeDraftKey('')) || key.startsWith(COMPOSE_ACTIVE_DRAFT_ID_KEY);

/** The name of the one editor of a host without tabs, in the browser tab's own storage. */
const PAGE = 'page';

/**
 * Mint a stable logical id. `crypto.randomUUID()`-preferring with a jsdom/older-runtime
 * fallback (same shape as the workspace's `mintTransientKey` / `mintDocumentSessionId`).
 */
export function mintComposeLogicalId(): string {
  const c = (globalThis as { crypto?: { randomUUID?: () => string } }).crypto;
  if (c?.randomUUID) {
    return c.randomUUID();
  }
  return `compose-lid-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`;
}

/** Where the draft of `tabId` is noted (null: a host without tabs), or null when it is not to be kept. */
function placeOf(tabId: string | null): { store: PersonalStorage; tab: string } | null {
  if (tabId === NO_DRAFT_TAB) return null;
  const store = personalStorage(tabId === null ? 'sessionStorage' : 'localStorage');
  return store && { store, tab: tabId ?? PAGE };
}

/** One draft: the tab it was started in, its logical id, and the {@link composeSeedKey} of what the tab was opened with. */
type DraftNote = [tab: string, id: string, seed: string];

function readNotes(store: PersonalStorage): DraftNote[] {
  try {
    const parsed = JSON.parse(store.getItem(COMPOSE_ACTIVE_DRAFT_ID_KEY) ?? '[]') as unknown;
    return Array.isArray(parsed)
      ? parsed.filter(
          (note): note is DraftNote =>
            Array.isArray(note) && note.length === 3 && note.every(part => typeof part === 'string') && note[1] !== ''
        )
      : [];
  } catch {
    return [];
  }
}

/** At most as many notes as drafts are kept. The oldest go first, those without a text before the others; those of this window stay. */
function trimNotes(notes: DraftNote[]): DraftNote[] {
  let excess = notes.length - MAX_RETAINED_DRAFTS;
  const dropOldest = (kept: DraftNote[], canGo: (id: string) => boolean): DraftNote[] =>
    kept.filter(([, id]) => {
      if (excess <= 0 || isDraftOfThisWindow(id) || !canGo(id)) return true;
      excess -= 1;
      return false;
    });
  return dropOldest(
    dropOldest(notes, id => !hasComposeDraft(id)),
    () => true
  );
}

/** What the drafts of this window were started from, by logical id, also when the note could not be written. */
const seedsOfThisWindow = new Map<string, string>();

/** Best-effort: storage can be full or blocked, and then there is no draft to get back. */
function changeNotes(tabId: string | null, change: (notes: DraftNote[], tab: string) => DraftNote[]): void {
  try {
    const place = placeOf(tabId);
    if (!place) return;
    const notes = trimNotes(change(readNotes(place.store), place.tab));
    if (notes.length === 0) place.store.removeItem(COMPOSE_ACTIVE_DRAFT_ID_KEY);
    else place.store.setItem(COMPOSE_ACTIVE_DRAFT_ID_KEY, JSON.stringify(notes));
  } catch {
    // best-effort
  }
}

/** What a tab is opened with, when that is not a stored document. */
export interface ComposeSeed {
  upload?: { sessionId: string; sessionFileId: string } | null;
  draft?: { ledgerRef?: string; sessionId?: string; html?: string } | null;
}

/** A short stand-in for a text (cyrb53). It tells the drafts of one tab apart; it does not protect anything. */
function digest(text: string): string {
  let h1 = 0xdeadbeef;
  let h2 = 0x41c6ce57;
  for (let i = 0; i < text.length; i += 1) {
    const code = text.charCodeAt(i);
    h1 = Math.imul(h1 ^ code, 2654435761);
    h2 = Math.imul(h2 ^ code, 1597334677);
  }
  h1 = Math.imul(h1 ^ (h1 >>> 16), 2246822507) ^ Math.imul(h2 ^ (h2 >>> 13), 3266489909);
  h2 = Math.imul(h2 ^ (h2 >>> 16), 2246822507) ^ Math.imul(h1 ^ (h1 >>> 13), 3266489909);
  return (4294967296 * (2097151 & h2) + (h1 >>> 0)).toString(36);
}

/** Tells apart what tabs are opened with. '' for a tab without an upload or a drafted text. Holds no text of the draft. */
export function composeSeedKey({ upload, draft }: ComposeSeed): string {
  if (upload?.sessionId && upload.sessionFileId) return `upload:${upload.sessionId}:${upload.sessionFileId}`;
  if (draft?.html) return `html:${draft.html.length}:${digest(draft.html)}`;
  if (draft?.ledgerRef && draft.sessionId) return `ledger:${draft.sessionId}:${draft.ledgerRef}`;
  return '';
}

/** The seed of a draft that was typed in a file from the person's computer. The file is not kept, so a tab cannot mount it again. */
export const BROWSED_FILE_SEED = 'file';

/** The draft with this seed was typed in an uploaded file, which a tab can mount again. */
export const isTextOfUpload = (seed: string): boolean => seed.startsWith('upload:');

/** The draft with this seed was typed in a file. As HTML it does not hold the file's original formatting. */
export const isTextOfFile = (seed: string): boolean => seed === BROWSED_FILE_SEED || isTextOfUpload(seed);

const LEDGER_SEED = /^ledger:([^:]+):(.+)$/;

/**
 * The session and ledger reference the draft with this seed was started from, or null. Such a text goes with its source: it is
 * shown, and named, only after the server has returned that row to the person.
 */
export function ledgerSourceOf(seed: string): { sessionId: string; ledgerRef: string } | null {
  const [, sessionId, ledgerRef] = LEDGER_SEED.exec(seed) ?? [];
  return sessionId && ledgerRef ? { sessionId, ledgerRef } : null;
}

/** An unsaved draft that was started in a tab. */
export interface ComposeTabDraft extends ComposeDraftEntry {
  /** The {@link composeSeedKey} of what the tab was opened with. */
  seed: string;
}

/**
 * The signed-in person's unsaved drafts that were started in `tabId` (null: a host without tabs) and have text, the one written
 * last first.
 */
export function draftsOfTab(tabId: string | null): ComposeTabDraft[] {
  const place = placeOf(tabId);
  if (!place) return [];
  return readNotes(place.store)
    .filter(([tab]) => tab === place.tab)
    .reverse()
    .flatMap(([, id, seed]) => {
      const draft = getComposeDraft(id);
      if (!draft || draft.html.length === 0) return [];
      seedsOfThisWindow.set(id, seed);
      return [{ ...draft, seed }];
    })
    .sort((a, b) => b.savedAt.localeCompare(a.savedAt));
}

/**
 * The draft to open in `tabId` when it is opened with `seed` ('' for nothing: then any draft of the tab whose source need not be
 * asked for), or null.
 */
export function draftToReopen(tabId: string | null, seed: string): ComposeTabDraft | null {
  return draftsOfTab(tabId).find(draft => (seed === '' ? !ledgerSourceOf(draft.seed) : draft.seed === seed)) ?? null;
}

/** Note `id` as a draft started in `tabId`, which was opened with `seed`. Drafts of the tab that have text stay noted. Never throws. */
export function persistActiveComposeLogicalId(id: string, tabId: string | null, seed = ''): void {
  if (!id) return;
  markDraftOfThisWindow(id);
  seedsOfThisWindow.set(id, seed);
  changeNotes(tabId, (notes, tab) => [
    ...notes.filter(note => note[1] !== id && (note[0] !== tab || getComposeDraft(note[1]) !== null)),
    [tab, id, seed],
  ]);
}

/** What the draft `id` of `tabId` was started from: as its note says, else as this window knows it. Undefined when neither does. */
export function seedOfDraft(id: string, tabId: string | null): string | undefined {
  const place = placeOf(tabId);
  const note = place && readNotes(place.store).find(([tab, noted]) => tab === place.tab && noted === id);
  return note ? note[2] : seedsOfThisWindow.get(id);
}

/**
 * Note the draft `id` of `tabId` when it has no note there. Called whenever its text is written, because a text without a note is
 * not found again, and the person may not have been known, or the storage may have been full, when the draft was started. Never throws.
 */
export function keepDraftNoted(id: string, tabId: string | null): void {
  const place = placeOf(tabId);
  if (!place || readNotes(place.store).some(note => note[0] === place.tab && note[1] === id)) return;
  persistActiveComposeLogicalId(id, tabId, seedsOfThisWindow.get(id));
}

/**
 * Forget the draft `id` of `tabId`. Called on first-Save promotion (the doc now has a real
 * `sprkDocumentId`/`speDriveItemId`, so its identity no longer comes from the transient
 * logical id) so a promoted document is never mis-recovered as an unsaved blank draft.
 */
export function clearActiveComposeLogicalId(id: string, tabId: string | null): void {
  changeNotes(tabId, (notes, tab) => notes.filter(note => note[0] !== tab || note[1] !== id));
}

/**
 * Start a NEW logical document in `tabId`: mint a fresh id and note it as a draft of the tab. Call at
 * USER-INITIATED new-doc mount doors (Blank page,
 * Open template, Browse, assistant-upload, AI-draft seed) — each is a distinct new document
 * whose id must persist so a subsequent reload recovers THIS document.
 */
export function startNewComposeLogicalId(tabId: string | null, seed = ''): string {
  const id = mintComposeLogicalId();
  persistActiveComposeLogicalId(id, tabId, seed);
  return id;
}

/**
 * FR-07(a) (task 012): make a Save-New (fork) filename distinct BY CONSTRUCTION so the server's SPE
 * PUT-by-path (which defaults to replace/version semantics — a same-name PUT re-versions the existing
 * drive-item) cannot coalesce the fork onto the ORIGINAL's file. Inserts a short unique token derived
 * from the fork's fresh transient key (a per-fork UUID) before the extension:
 *   "Contract.docx" → "Contract (copy 3f2a1b).docx".
 * Collision-safe without any drive-listing round-trip (the duplicate window the escalation trigger
 * warns about) — every fork mints a fresh key, so every fork name is distinct. The client sends this as
 * the create-on-save `displayName`, so the server writes to a NON-existing path and Graph mints a
 * DISTINCT item (a real fork); the client shows the same name (no server round-trip to reconcile).
 */
export function uniquifyForkFileName(fileName: string | undefined, forkKey: string): string {
  const token =
    forkKey
      .replace(/[^a-z0-9]/gi, '')
      .slice(0, 6)
      .toLowerCase() || Date.now().toString(36).slice(-6);
  const base = fileName && fileName.trim().length > 0 ? fileName : 'Untitled document.docx';
  const dot = base.lastIndexOf('.');
  return dot > 0 ? `${base.slice(0, dot)} (copy ${token})${base.slice(dot)}` : `${base} (copy ${token})`;
}
