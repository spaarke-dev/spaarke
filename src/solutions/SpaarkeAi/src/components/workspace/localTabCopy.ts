/**
 * localTabCopy — the browser's own copy of the open tabs of one host record, for the signed-in person (`personalStorage`).
 *
 * The copy holds what `sessionTabContentRules` permits: ids, settings and general titles. One exception: the text of an unsaved
 * Compose draft stays in the copy until the server has confirmed that it is stored, because until then this is the only copy.
 * Reading applies the same rule to whatever is found and writes the reduced copy back.
 */

import { personalStorage } from '@spaarke/ui-components';
import type { SerializableWorkspaceTab, WorkspaceTabPersistenceSnapshot } from './WorkspaceTabManager';
import { generalTitleOf, reduceTabData, unsavedDraftHtmlOf, withDraftHtml } from './sessionTabContentRules';
import { firstSeenAt, isUnnamedDraftExpired, keepOnlyDrafts } from './unnamedCopy';

/** One tab of the copy. */
export interface LocalTab extends SerializableWorkspaceTab {
  /** Set with a draft text: the session the draft was opened in, when there was one. */
  sessionId?: string;
}

export interface LocalTabCopy extends WorkspaceTabPersistenceSnapshot {
  tabs: LocalTab[];
}

/** The tab as the copy may hold it, or null for a type without a row. `keepDraft` keeps the text of an unsaved draft. */
export function reduceForLocalCopy(tab: SerializableWorkspaceTab, keepDraft: boolean): LocalTab | null {
  const displayName = generalTitleOf(tab.widgetType);
  if (displayName === undefined || typeof tab.id !== 'string') return null;
  const html = keepDraft ? unsavedDraftHtmlOf(tab.widgetType, tab.widgetData) : null;
  const reduced = reduceTabData(tab.widgetType, tab.widgetData);
  const sessionId = html !== null ? (tab as LocalTab).sessionId : undefined;
  return {
    id: tab.id,
    widgetType: tab.widgetType,
    widgetData: html === null ? reduced : withDraftHtml(reduced, html),
    displayName,
    ...(typeof sessionId === 'string' ? { sessionId } : {}),
  };
}

export const holdsDraft = (tab: SerializableWorkspaceTab): boolean => unsavedDraftHtmlOf(tab.widgetType, tab.widgetData) !== null;

function store(key: string, copy: LocalTabCopy): void {
  try {
    personalStorage()?.setItem(key, JSON.stringify(copy));
  } catch {
    /* localStorage may be unavailable (quota / private mode) — best-effort only. */
  }
}

function parseCopy(raw: string | null): LocalTabCopy | null {
  if (!raw) return null;
  try {
    const parsed = JSON.parse(raw) as LocalTabCopy | null;
    if (!parsed || !Array.isArray(parsed.tabs)) return null;
    return {
      tabs: parsed.tabs
        .map((tab) => (tab && typeof tab === 'object' ? reduceForLocalCopy(tab, true) : null))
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
 * `isStored` says whether the server has confirmed it holds a tab's draft text; that text then leaves the copy. A draft in the
 * existing copy whose tab is not open is kept: it leaves only when it is stored, or with {@link removeLocalTab}.
 */
export function writeLocalTabCopy(
  key: string,
  snapshot: WorkspaceTabPersistenceSnapshot,
  sessionId: string | null | undefined,
  isStored: (tabId: string, html: string) => boolean
): void {
  const open = snapshot.tabs
    .map((tab) => {
      const html = unsavedDraftHtmlOf(tab.widgetType, tab.widgetData);
      return reduceForLocalCopy(sessionId ? { ...tab, sessionId } as LocalTab : tab, html !== null && !isStored(tab.id, html));
    })
    .filter((tab): tab is LocalTab => tab !== null);
  const openIds = new Set(open.map((tab) => tab.id));
  const drafts = (readLocalTabCopy(key)?.tabs ?? []).filter((tab) => {
    const html = unsavedDraftHtmlOf(tab.widgetType, tab.widgetData);
    return html !== null && !openIds.has(tab.id) && !isStored(tab.id, html);
  });
  store(key, { tabs: [...open, ...drafts], activeTabId: snapshot.activeTabId });
}

/** Remove a tab the person closed, with its draft text. */
export function removeLocalTab(key: string, tabId: string): void {
  const copy = readLocalTabCopy(key);
  if (!copy?.tabs.some((tab) => tab.id === tabId)) return;
  store(key, { ...copy, tabs: copy.tabs.filter((tab) => tab.id !== tabId) });
}

const withoutSession = ({ sessionId: _sessionId, ...tab }: LocalTab): LocalTab => tab;

/**
 * Session `sessionId` was deleted: keep the text of `drafts` in the copy, and take its session off every draft of it, so that any
 * session opens them. False when the text could not be written.
 */
export function keepDraftsOfDeletedSession(key: string, sessionId: string, drafts: readonly SerializableWorkspaceTab[]): boolean {
  const copy = readLocalTabCopy(key);
  const kept = drafts.flatMap((tab) => reduceForLocalCopy(withoutSession(tab), true) ?? []);
  const others = (copy?.tabs ?? [])
    .map((tab) => (tab.sessionId === sessionId ? withoutSession(tab) : tab))
    .filter((tab) => (holdsDraft(tab) && !!tab.sessionId) || !kept.some(({ id }) => id === tab.id));
  if (kept.length + others.length > 0) store(key, { tabs: [...others, ...kept], activeTabId: copy?.activeTabId ?? null });
  const written = (readLocalTabCopy(key)?.tabs ?? []).map((tab) => JSON.stringify(tab));
  return kept.every((tab) => written.includes(JSON.stringify(tab)));
}

/** Take the draft texts that the server has confirmed out of the copy. */
export function dropStoredDrafts(key: string, isStored: (tabId: string, html: string) => boolean): void {
  const copy = readLocalTabCopy(key);
  if (!copy?.tabs.some(holdsDraft)) return;
  const tabs = copy.tabs
    .map((tab) => {
      const html = unsavedDraftHtmlOf(tab.widgetType, tab.widgetData);
      return html !== null && isStored(tab.id, html) ? reduceForLocalCopy(tab, false) : tab;
    })
    .filter((tab): tab is LocalTab => tab !== null && tab.widgetData !== null);
  store(key, { ...copy, tabs });
}

/** The tabs of the copy to open in `sessionId`. A tab with a draft belongs to the session it was opened in, if there was one. */
export function localTabsOf(copy: LocalTabCopy | null, sessionId: string | null | undefined): LocalTab[] {
  return (copy?.tabs ?? []).filter((tab) => !holdsDraft(tab) || !tab.sessionId || tab.sessionId === sessionId);
}
