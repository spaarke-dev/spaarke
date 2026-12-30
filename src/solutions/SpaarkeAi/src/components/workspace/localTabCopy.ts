/**
 * localTabCopy — the browser's own copy of the open tabs of one host record, for the signed-in person (`personalStorage`).
 *
 * The copy holds what `sessionTabContentRules` permits: ids, settings and general titles. One exception: the text of an unsaved
 * Compose draft stays in the copy until the server has confirmed that it holds that text, because until then this is the only copy.
 * That the server holds the tab is not enough: it can have the tab without the text, and lets it go when a save leaves it out.
 * A tab that was opened with a drafted text or an upload, and in which the person typed, stays with its ids for as long as it has
 * that text: the editor finds it under the id of the tab, once the server has returned the source.
 * A blank page whose text the server has confirmed stays without that text, for the session it is in: the editor can have a newer
 * text for it, which is looked for when the server does not return the session any more.
 * Reading applies the same rule to whatever is found and writes the reduced copy back.
 * Every window of the record writes this one copy. A window keeps the text of a tab that it does not have (`IsTextElsewhere`).
 * The copy is cut to the newest tabs with text, as many as the draft store has texts ({@link pruneLocalTabCopy}).
 */

import { personalStorage } from '@spaarke/ui-components';
import { MAX_RETAINED_DRAFTS } from '@spaarke/compose-components/widgets/composeDraftStore';
import { distinctTabId, type SerializableWorkspaceTab, type WorkspaceTabPersistenceSnapshot } from './WorkspaceTabManager';
import { noTextElsewhere, type IsTextElsewhere, type OpenTabClaims } from './openTabClaims';
import {
  generalTitleOf,
  isOpenedFrom,
  ledgerSessionOf,
  reduceTabData,
  unsavedDraftHtmlOf,
  uploadSessionOf,
  withDraftHtml,
} from './sessionTabContentRules';
import { firstSeenAt, isUnnamedDraftExpired, keepOnlyDrafts } from './unnamedCopy';

/** One tab of the copy. */
export interface LocalTab extends SerializableWorkspaceTab {
  /** Set with unsaved text, a drafted answer, an upload or a blank page: the session the tab was opened in, when there was one. */
  sessionId?: string;
  /**
   * The person typed in the tab, and the text is in the editor's draft store under the id of the tab. A draft text in this copy is
   * then that text as it was when the copy was written; the draft store can have a newer one.
   */
  isTextHere?: true;
}

export interface LocalTabCopy extends WorkspaceTabPersistenceSnapshot {
  tabs: LocalTab[];
}

/** The tab was opened with a drafted text or an upload of a session. */
const hasSource = (tab: SerializableWorkspaceTab): boolean =>
  tab.widgetType === 'compose' && (ledgerSessionOf(tab.widgetData) !== null || uploadSessionOf(tab.widgetData) !== null);

/** A Compose tab without a document, a source or a text in the copy, which belongs to a session. */
const isBlankOfSession = (tab: LocalTab): boolean =>
  tab.widgetType === 'compose' && tab.widgetData === null && !!tab.sessionId;

/** The tab as the copy may hold it, or null for a type without a row. `keepDraft` keeps the text of an unsaved draft. */
export function reduceForLocalCopy(tab: SerializableWorkspaceTab, keepDraft: boolean): LocalTab | null {
  const displayName = generalTitleOf(tab.widgetType);
  if (displayName === undefined || typeof tab.id !== 'string') return null;
  const html = keepDraft ? unsavedDraftHtmlOf(tab.widgetType, tab.widgetData) : null;
  const reduced = reduceTabData(tab.widgetType, tab.widgetData);
  const isTextHere = (html !== null || reduced !== null) && (tab as LocalTab).isTextHere === true;
  const isOfSession = html !== null || isTextHere || (reduced === null ? tab.widgetType === 'compose' : hasSource(tab));
  const sessionId = isOfSession ? (tab as LocalTab).sessionId : undefined;
  return {
    id: tab.id,
    widgetType: tab.widgetType,
    widgetData: html === null ? reduced : withDraftHtml(reduced, html),
    displayName,
    ...(typeof sessionId === 'string' ? { sessionId } : {}),
    ...(isTextHere ? { isTextHere } : {}),
  };
}

export const holdsDraft = (tab: SerializableWorkspaceTab): boolean => unsavedDraftHtmlOf(tab.widgetType, tab.widgetData) !== null;

/** The tab is in this copy because of its unsaved text. */
export const isKeptHere = (tab: LocalTab): boolean => holdsDraft(tab) || tab.isTextHere === true;

/** Says whether the server holds a tab's draft text. */
export type IsStored = (tabId: string, html: string) => boolean;

/** The server holds the unsaved text of the tab. It never does for a text that this copy only names. */
const isTextStored = (tab: LocalTab, sessionId: string | null | undefined, isStored: IsStored): boolean => {
  const html = unsavedDraftHtmlOf(tab.widgetType, tab.widgetData);
  return tab.sessionId === (sessionId ?? undefined) && html !== null && isStored(tab.id, html);
};

function store(key: string, copy: LocalTabCopy): void {
  try {
    personalStorage()?.setItem(key, JSON.stringify(copy));
    // eslint-disable-next-line no-restricted-syntax -- a full or blocked storage: callers read the copy back where it matters
  } catch {
    /* localStorage may be unavailable (quota / private mode) — best-effort only. */
  }
}

const withoutSession = ({ sessionId: _sessionId, ...tab }: LocalTab): LocalTab => tab;

const withoutText = ({ sessionId: _sessionId, isTextHere: _isTextHere, ...tab }: LocalTab): LocalTab => tab;

/**
 * Write `next` in place of `before`, with every text of `before` that is elsewhere: its tab stays marked, in the session it is kept
 * for, and only another text of the tab replaces the one in it.
 */
function replace(key: string, before: LocalTabCopy | null, next: LocalTabCopy, isTextElsewhere: IsTextElsewhere): void {
  const tabs = [...next.tabs];
  for (const tab of before?.tabs ?? []) {
    const isKept = isKeptHere(tab);
    const html = unsavedDraftHtmlOf(tab.widgetType, tab.widgetData);
    if (!isKept && !hasSource(tab)) continue;
    if (!isTextElsewhere({ id: tab.id, sessionId: tab.sessionId, html, isKept })) continue;
    const index = tabs.findIndex(({ id }) => id === tab.id);
    if (index < 0) {
      tabs.push(isKept ? tab : { ...tab, isTextHere: true });
    } else if (isKept) {
      const other = tabs[index];
      const session = tab.sessionId ? { sessionId: tab.sessionId } : {};
      if (holdsDraft(other)) tabs[index] = { ...withoutSession(other), ...session };
      else tabs[index] = html === null ? { ...withoutText(other), ...session, isTextHere: true } : tab;
    }
  }
  store(key, { ...next, tabs });
}

function parseCopy(raw: string | null): LocalTabCopy | null {
  if (!raw) return null;
  try {
    const parsed = JSON.parse(raw) as LocalTabCopy | null;
    if (!parsed || !Array.isArray(parsed.tabs)) return null;
    return {
      tabs: parsed.tabs
        .map((tab: unknown) => (tab && typeof tab === 'object' ? reduceForLocalCopy(tab as LocalTab, true) : null))
        .filter((tab): tab is LocalTab => tab !== null),
      activeTabId: typeof parsed.activeTabId === 'string' ? parsed.activeTabId : null,
    };
  } catch {
    return null;
  }
}

/** The stored copy `raw`, which names no person, with its unsaved drafts only, or null when it has none or they are too old. */
function draftTabsIn(raw: string, now: number): (LocalTabCopy & { seenAt: number }) | null {
  const tabs = (parseCopy(raw)?.tabs ?? []).filter(holdsDraft);
  if (tabs.length === 0) return null;
  const seenAt = firstSeenAt((JSON.parse(raw) as { seenAt?: unknown }).seenAt, now);
  return isUnnamedDraftExpired(seenAt, now) ? null : { tabs, activeTabId: null, seenAt };
}

/** The person's copy under `key`, or null when there is none or it cannot be read. */
export function readLocalTabCopy(key: string): LocalTabCopy | null {
  try {
    keepOnlyDrafts(key, draftTabsIn);
    const raw = personalStorage()?.getItem(key) ?? null;
    const copy = parseCopy(raw);
    if (copy && JSON.stringify(copy) !== raw) store(key, copy);
    return copy;
  } catch {
    return null;
  }
}

/**
 * Write the open tabs to the copy under `key`.
 *
 * `isStored` says what the server has confirmed it holds; that text then leaves the copy. A tab with unsaved text in the
 * existing copy that is not open is kept: it leaves only when it is stored, or with {@link removeLocalTab}.
 */
export function writeLocalTabCopy(
  key: string,
  snapshot: WorkspaceTabPersistenceSnapshot,
  sessionId: string | null | undefined,
  isStored: IsStored,
  isTextElsewhere: IsTextElsewhere = noTextElsewhere
): void {
  const before = readLocalTabCopy(key);
  const open = snapshot.tabs
    .map((tab) => {
      const html = unsavedDraftHtmlOf(tab.widgetType, tab.widgetData);
      return reduceForLocalCopy(sessionId ? { ...tab, sessionId } as LocalTab : tab, html !== null && !isStored(tab.id, html));
    })
    .filter((tab): tab is LocalTab => tab !== null);
  const openIds = new Set(open.map((tab) => tab.id));
  const drafts = (before?.tabs ?? []).filter(
    (tab) => isKeptHere(tab) && !openIds.has(tab.id) && !isTextStored(tab, sessionId, isStored)
  );
  replace(key, before, { tabs: [...open, ...drafts], activeTabId: snapshot.activeTabId }, isTextElsewhere);
}

/** The tabs with text beyond the {@link MAX_RETAINED_DRAFTS} newest, without those open in this window. */
const oldTabsOf = (copy: LocalTabCopy | null, isOpenHere: (tabId: string) => boolean): LocalTab[] =>
  (copy?.tabs ?? [])
    .filter(isKeptHere)
    .slice(MAX_RETAINED_DRAFTS)
    .filter((tab) => !isOpenHere(tab.id));

/**
 * Cut the copy under `key` to the newest tabs with text, and those open in this window. A tab that another window has open
 * stays. The copy holds no times: a write puts the open tabs first and leaves the others in their order, so a tab nearer the
 * start was open more recently.
 */
export async function pruneLocalTabCopy(
  key: string,
  claims: Pick<OpenTabClaims, 'claim' | 'release'>,
  isOpenHere: (tabId: string) => boolean,
  isTextElsewhere: IsTextElsewhere
): Promise<void> {
  const old = oldTabsOf(readLocalTabCopy(key), isOpenHere);
  if (old.length === 0) return;
  const opener = {};
  try {
    // A claim is given only when no other window has the tab, and holds it until the copy is written.
    const areFree = await Promise.all(old.map((tab) => claims.claim(distinctTabId(tab.id, tab.sessionId) ?? tab.id, opener)));
    const freeIds = new Set(old.filter((_, index) => areFree[index]).map(({ id }) => id));
    const copy = readLocalTabCopy(key);
    const cut = new Set(oldTabsOf(copy, isOpenHere).filter(({ id }) => freeIds.has(id)));
    if (!copy || cut.size === 0) return;
    replace(key, copy, { ...copy, tabs: copy.tabs.filter((tab) => !cut.has(tab)) }, isTextElsewhere);
  } finally {
    claims.release(opener);
  }
}

/** Remove a tab the person closed, with its draft text. */
export function removeLocalTab(key: string, tabId: string, isTextElsewhere: IsTextElsewhere = noTextElsewhere): void {
  const copy = readLocalTabCopy(key);
  if (!copy?.tabs.some((tab) => tab.id === tabId)) return;
  replace(key, copy, { ...copy, tabs: copy.tabs.filter((tab) => tab.id !== tabId) }, isTextElsewhere);
}

/**
 * Session `sessionId` was deleted: keep the text of `drafts` in the copy, and take its session off every draft of it, so that any
 * session opens them. What was opened from the ledger of that session cannot be loaded any more, so it is not kept. A tab with
 * text that is kept for another session stays there: the text can be the person's own. False when the text could not be written.
 */
export function keepDraftsOfDeletedSession(
  key: string,
  sessionId: string,
  drafts: readonly SerializableWorkspaceTab[],
  isTextElsewhere: IsTextElsewhere = noTextElsewhere
): boolean {
  const copy = readLocalTabCopy(key);
  const kept = drafts.flatMap((tab) => reduceForLocalCopy(withoutSession(tab), true) ?? []);
  const others = (copy?.tabs ?? [])
    .filter((tab) => ledgerSessionOf(tab.widgetData) !== sessionId || (isKeptHere(tab) && tab.sessionId !== sessionId))
    .map((tab) => (tab.sessionId === sessionId ? withoutSession(tab) : tab))
    .filter((tab) => (isKeptHere(tab) && !!tab.sessionId) || !kept.some(({ id }) => id === tab.id));
  // A tab keeps its place in the copy, which says how new it is; one that the copy did not have is the newest.
  const placeOf = (tab: LocalTab): number => copy?.tabs.findIndex(({ id }) => id === tab.id) ?? -1;
  if (copy || kept.length > 0) {
    const tabs = [...others, ...kept].sort((a, b) => placeOf(a) - placeOf(b));
    replace(key, copy, { tabs, activeTabId: copy?.activeTabId ?? null }, isTextElsewhere);
  }
  const written = (readLocalTabCopy(key)?.tabs ?? []).map((tab) => JSON.stringify(tab));
  return kept.every((tab) => written.includes(JSON.stringify(tab)));
}

/** The text of a tab without a source, as far as it is the person's own, or null. */
export type OwnTextOf = (tab: SerializableWorkspaceTab & Pick<LocalTab, 'isTextHere'>) => string | null;

/**
 * The server does not return session `sessionId` to the person any more. A tab of the session stays only for a text of the
 * person's own (`ownTextOf`), with nothing else than that text: a tab of a drafted answer or an upload of the session goes, with
 * what was typed in it. A tab of a drafted answer or an upload of another session stays as it is: the server is asked for that one.
 * A copy that has a tab of the session, and the copy of the surface the session was open on (`isSurface`), also lose every other
 * tab without typed text: the server can have returned it for the session.
 */
export function keepOwnTextOfLostSession(
  key: string,
  sessionId: string,
  isSurface: boolean,
  isTextElsewhere: IsTextElsewhere = noTextElsewhere,
  ownTextOf: OwnTextOf = (tab) => unsavedDraftHtmlOf(tab.widgetType, tab.widgetData)
): void {
  const copy = readLocalTabCopy(key);
  const isOfSession = (tab: LocalTab): boolean => tab.sessionId === sessionId || isOpenedFrom(tab.widgetData, sessionId);
  if (!copy || !(isSurface || copy.tabs.some(isOfSession))) return;
  const tabs = copy.tabs.flatMap((tab): LocalTab[] => {
    if (isOpenedFrom(tab.widgetData, sessionId)) return [];
    const isOther = tab.sessionId ? tab.sessionId !== sessionId : isKeptHere(tab);
    if (isOther || (isKeptHere(tab) && hasSource(tab))) return [tab];
    if (hasSource(tab)) return [withoutSession(tab)];
    const html = ownTextOf(tab);
    return html === null ? [] : [{ ...tab, widgetData: withDraftHtml(null, html) }];
  });
  replace(key, copy, { ...copy, tabs }, isTextElsewhere);
}

/** Take the unsaved texts of session `sessionId` that the server has confirmed out of the copy. */
export function dropStoredDrafts(key: string, isStored: IsStored, sessionId?: string): void {
  const copy = readLocalTabCopy(key);
  if (!copy?.tabs.some(isKeptHere)) return;
  const tabs = copy.tabs
    .map((tab) =>
      isKeptHere(tab) && isTextStored(tab, sessionId, isStored)
        ? reduceForLocalCopy({ ...withoutText(tab), sessionId } as LocalTab, false)
        : tab
    )
    .filter((tab): tab is LocalTab => tab !== null && (tab.widgetData !== null || isBlankOfSession(tab)));
  store(key, { ...copy, tabs });
}

/**
 * The tabs of the copy to open in `sessionId`. A tab with unsaved text, and a blank page, belong to the session they were opened in,
 * if there was one.
 */
export function localTabsOf(copy: LocalTabCopy | null, sessionId: string | null | undefined): LocalTab[] {
  return (copy?.tabs ?? []).filter(
    (tab) => !(isKeptHere(tab) || isBlankOfSession(tab)) || !tab.sessionId || tab.sessionId === sessionId
  );
}
