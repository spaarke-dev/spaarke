/**
 * sessionTabSaver — saves the open tabs of a chat session to the server.
 *
 * Rules it owns, per session:
 *   - Nothing is saved before {@link SessionTabSaver.received} says that this browser has the session's stored tabs: a save lists
 *     every open tab, so one that does not know the stored tabs would remove them.
 *   - The ids of tabs the person closed, and of drafts the person discarded or saved as a document, are sent with every save until
 *     one that carried them has succeeded. The server removes a stored unsaved draft for no other reason.
 *   - A session can be opened with its stored tabs out of view. Every save then carries those tabs beside the open ones, unchanged,
 *     so they stay stored; they are never named as closed or discarded.
 *   - One save at a time, so an older list never arrives after a newer one.
 *   - A save that could not reach the store is tried again. A save that was refused as too large, or for adding too many tabs, is
 *     reported and waits for the next change of the tabs; nothing is cut.
 */

import { isApiError, isAuthFailure, problemOf } from '@spaarke/auth';
import type { SerializableWorkspaceTab, WorkspaceTabPersistenceSnapshot } from './WorkspaceTabManager';
import { unsavedDraftHtmlOf } from './sessionTabContentRules';

/** Why the open tabs are not saved: one draft is too large, all tabs together are, or there are too many new ones. */
export type TabSaveProblem = 'draft-too-large' | 'tabs-too-large' | 'too-many-tabs';

/** The server's error code of a save with one draft over the size limit. Any other 413 is about the whole save. */
const DRAFT_TOO_LARGE_CODE = 'session.tab-draft-too-large';

/** The server's error code of a save that adds more tabs than one save may. */
const TOO_MANY_TABS_CODE = 'session.too-many-tabs';

const SAVE_DELAY_MS = 200;
const RETRY_DELAYS_MS = [2_000, 5_000, 15_000, 60_000];

/** How long to wait before attempt number `failures` + 1. */
export function retryDelay(failures: number): number {
  return RETRY_DELAYS_MS[Math.min(failures, RETRY_DELAYS_MS.length - 1)];
}

export interface TabSaveBody extends WorkspaceTabPersistenceSnapshot {
  closedTabIds?: string[];
  discardedDraftTabIds?: string[];
}

export interface SessionTabSaverOptions {
  /** An open tab shows the same thing as a stored one. */
  isSameTab: (open: SerializableWorkspaceTab, stored: SerializableWorkspaceTab) => boolean;
  /** Sends one save. Rejects as `authenticatedFetch` does. */
  send: (sessionId: string, body: TabSaveBody) => Promise<void>;
  /** The reason why the session's tabs are not saved has changed; null once a save has succeeded. */
  onProblem?: (sessionId: string, problem: TabSaveProblem | null) => void;
  /** A save has succeeded. */
  onSaved?: (sessionId: string) => void;
  /** A save has failed, for a reason other than an unknown session. */
  onFailure?: (sessionId: string, error: unknown) => void;
}

interface SessionSaves {
  isReceived: boolean;
  pending: WorkspaceTabPersistenceSnapshot | null;
  closed: Set<string>;
  discarded: Set<string>;
  timer: ReturnType<typeof setTimeout> | null;
  isSending: boolean;
  failures: number;
  /** The draft text the server holds, by tab id. */
  storedDrafts: Map<string, string>;
  /** Stored tabs that are not shown. */
  unseen: SerializableWorkspaceTab[];
}

/** The fault may pass: no answer, a time-out, a limit on the number of requests, or a server fault. */
export function isTemporaryFault(error: unknown): boolean {
  if (isAuthFailure(error)) return false;
  if (!isApiError(error)) return true;
  return error.status >= 500 || error.status === 408 || error.status === 429;
}

export class SessionTabSaver {
  private readonly _sessions = new Map<string, SessionSaves>();
  private _isStopped = false;

  constructor(private readonly _options: SessionTabSaverOptions) {}

  private _of(sessionId: string): SessionSaves {
    let session = this._sessions.get(sessionId);
    if (!session) {
      session = {
        isReceived: false,
        pending: null,
        closed: new Set(),
        discarded: new Set(),
        timer: null,
        isSending: false,
        failures: 0,
        storedDrafts: new Map(),
        unseen: [],
      };
      this._sessions.set(sessionId, session);
    }
    return session;
  }

  /** The session's stored tabs are about to be loaded: nothing is saved for it until they are {@link received}. */
  expect(sessionId: string): void {
    const session = this._of(sessionId);
    session.isReceived = false;
    session.pending = null;
    this._clearTimer(session);
  }

  /**
   * This browser has the session's stored tabs (none, when the server knows no such session): saves may start. With `visible`,
   * the stored tabs are kept out of view and only these are shown.
   */
  received(
    sessionId: string,
    stored: WorkspaceTabPersistenceSnapshot | null,
    visible?: WorkspaceTabPersistenceSnapshot
  ): void {
    const session = this._of(sessionId);
    session.isReceived = true;
    session.storedDrafts.clear();
    this._rememberDrafts(session, stored);
    // The server keeps a tab it returned without content by itself.
    session.unseen = visible ? (stored?.tabs ?? []).filter((tab) => !tab.state) : [];
    if (visible) this._separateUnseen(session, visible.tabs);
  }

  isReceived(sessionId: string): boolean {
    return this._sessions.get(sessionId)?.isReceived === true;
  }

  /** Ids of closed tabs or discarded drafts wait for a save. */
  hasUnsentIds(sessionId: string): boolean {
    const session = this._sessions.get(sessionId);
    return !!session && session.closed.size + session.discarded.size > 0;
  }

  /** Save the open tabs shortly. Until the session's stored tabs were received this does nothing. */
  save(sessionId: string, snapshot: WorkspaceTabPersistenceSnapshot): void {
    const session = this._of(sessionId);
    if (!session.isReceived) return;
    this._separateUnseen(session, snapshot.tabs);
    session.pending = snapshot;
    session.failures = 0;
    this._schedule(sessionId, session, SAVE_DELAY_MS);
  }

  /** The person closed the tab. */
  tabClosed(sessionId: string, tabId: string): void {
    const session = this._of(sessionId);
    session.closed.add(tabId);
    session.storedDrafts.delete(tabId);
  }

  /** The person discarded the tab's unsaved draft, or saved it as a document. */
  draftDiscarded(sessionId: string, tabId: string): void {
    const session = this._of(sessionId);
    session.discarded.add(tabId);
    session.storedDrafts.delete(tabId);
  }

  /** The server holds `html` as the draft of tab `tabId`. */
  isDraftStored(sessionId: string | null | undefined, tabId: string, html: string): boolean {
    return !!sessionId && this._sessions.get(sessionId)?.storedDrafts.get(tabId) === html;
  }

  /** Send a waiting save of the session now, for example because the person goes to another session. */
  flush(sessionId: string): void {
    const session = this._sessions.get(sessionId);
    if (session?.pending) void this._send(sessionId, session);
  }

  /** Allow saves (again), after {@link stop}. */
  start(): void {
    this._isStopped = false;
  }

  /** The page goes away: a save that is under way finishes, no other one starts. */
  stop(): void {
    this._isStopped = true;
    for (const session of this._sessions.values()) this._clearTimer(session);
  }

  private _clearTimer(session: SessionSaves): void {
    if (session.timer !== null) clearTimeout(session.timer);
    session.timer = null;
  }

  private _schedule(sessionId: string, session: SessionSaves, delayMs: number): void {
    if (this._isStopped) return;
    this._clearTimer(session);
    session.timer = setTimeout(() => void this._send(sessionId, session), delayMs);
  }

  private async _send(sessionId: string, session: SessionSaves): Promise<void> {
    this._clearTimer(session);
    // The save under way starts the next one when it is done.
    if (session.isSending || !session.pending) return;
    const snapshot = session.pending;
    const tabs = [...snapshot.tabs, ...session.unseen];
    const closed = [...session.closed];
    const discarded = [...session.discarded];
    session.pending = null;
    session.isSending = true;
    try {
      await this._options.send(sessionId, {
        ...snapshot,
        tabs,
        ...(closed.length > 0 ? { closedTabIds: closed } : {}),
        ...(discarded.length > 0 ? { discardedDraftTabIds: discarded } : {}),
      });
      session.isSending = false;
      session.failures = 0;
      closed.forEach((id) => session.closed.delete(id));
      discarded.forEach((id) => session.discarded.delete(id));
      this._rememberDrafts(session, { ...snapshot, tabs });
      this._options.onProblem?.(sessionId, null);
      this._options.onSaved?.(sessionId);
    } catch (error) {
      session.isSending = false;
      this._onFailure(sessionId, session, snapshot, error);
    }
    if (session.pending && session.timer === null) this._schedule(sessionId, session, SAVE_DELAY_MS);
  }

  /** An unseen tab that is open now is the open one's from here on, also after the person closes it. Ids stay distinct. */
  private _separateUnseen(session: SessionSaves, open: readonly SerializableWorkspaceTab[]): void {
    const ids = new Set([...open, ...session.unseen].map((tab) => tab.id));
    session.unseen = session.unseen
      .filter((stored) => !open.some((tab) => this._options.isSameTab(tab, stored)))
      .map((stored) => {
        if (!open.some((tab) => tab.id === stored.id)) return stored;
        let sequence = Date.now() * 1000;
        const idOf = (): string => `wstab-${sequence}-${stored.widgetType}`;
        while (ids.has(idOf())) sequence += 1;
        ids.add(idOf());
        return { ...stored, id: idOf() };
      });
  }

  private _onFailure(
    sessionId: string,
    session: SessionSaves,
    snapshot: WorkspaceTabPersistenceSnapshot,
    error: unknown
  ): void {
    // The server does not know the session (yet): nothing is stored for it, so there is nothing to report.
    if (isApiError(error, 404)) return;
    this._options.onFailure?.(sessionId, error);
    const code = problemOf(error)?.errorCode;
    if (isApiError(error, 400) && code === TOO_MANY_TABS_CODE) {
      this._options.onProblem?.(sessionId, 'too-many-tabs');
      return;
    }
    if (isApiError(error, 413)) {
      this._options.onProblem?.(sessionId, code === DRAFT_TOO_LARGE_CODE ? 'draft-too-large' : 'tabs-too-large');
      return;
    }
    if (!isTemporaryFault(error) || session.pending) return;
    session.pending = snapshot;
    this._schedule(sessionId, session, retryDelay(session.failures));
    session.failures += 1;
  }

  private _rememberDrafts(session: SessionSaves, snapshot: WorkspaceTabPersistenceSnapshot | null): void {
    for (const tab of snapshot?.tabs ?? []) {
      const html = unsavedDraftHtmlOf(tab.widgetType, tab.widgetData);
      if (html !== null && !session.closed.has(tab.id) && !session.discarded.has(tab.id)) session.storedDrafts.set(tab.id, html);
    }
  }
}
