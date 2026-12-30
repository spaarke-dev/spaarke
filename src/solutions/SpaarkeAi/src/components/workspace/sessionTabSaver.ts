/**
 * sessionTabSaver — saves the open tabs of a chat session to the server.
 *
 * Rules it owns, per session:
 *   - Nothing is saved before {@link SessionTabSaver.received} says that this browser has the session's stored tabs: a save lists
 *     every open tab, so one that does not know the stored tabs would remove them.
 *   - The ids of tabs the person closed, and of drafts the person discarded or saved as a document, are sent with every save until
 *     one that carried them has succeeded. The server removes a stored unsaved draft for no other reason.
 *   - Every save says which stored tabs this window knows: those it received and those it has saved. Another stored tab that the
 *     save leaves out was added by another window, and stays.
 *   - A session can be opened with its stored tabs out of view. Every save then carries those tabs beside the open ones, unchanged,
 *     so they stay stored; they are never named as closed or discarded.
 *   - One save at a time, so an older list never arrives after a newer one.
 *   - A save that could not reach the store is tried again. A save that was refused is reported and waits for the next change of
 *     the tabs; nothing is cut.
 *   - When the server no longer has the session, nothing more is sent for it, and its tabs go to {@link SessionTabSaverOptions.onDeleted}:
 *     the text of a draft that was only on the server is then only there.
 */

import { isApiError, isAuthFailure, problemOf } from '@spaarke/auth';
import type { SerializableWorkspaceTab, WorkspaceTabPersistenceSnapshot } from './WorkspaceTabManager';
import { unsavedDraftHtmlOf } from './sessionTabContentRules';

/**
 * Why the open tabs are not saved: one draft is too large, all tabs together are, there are too many new ones, the person's sign-in
 * has ended, or the server refused them for another reason, such as a draft that names its document or Analysis by something that
 * is not an id (`session.tab-reference-invalid`).
 */
export type TabSaveProblem = 'draft-too-large' | 'tabs-too-large' | 'too-many-tabs' | 'sign-in' | 'refused';

/** The server's error code of a save with one draft over the size limit. Any other 413 is about the whole save. */
const DRAFT_TOO_LARGE_CODE = 'session.tab-draft-too-large';

/** The server's error code of a save that adds more tabs than one save may. */
const TOO_MANY_TABS_CODE = 'session.too-many-tabs';

/**
 * The server's error codes (404) of a save for a session it no longer has. The second one does not say whether the session is gone
 * or belongs to someone else.
 */
export const NO_SESSION_CODES: readonly unknown[] = ['session.deleted', 'session.not-found-or-not-owned'];

const SAVE_DELAY_MS = 200;
const RETRY_DELAYS_MS = [2_000, 5_000, 15_000, 60_000];

/** How long to wait before attempt number `failures` + 1. */
export function retryDelay(failures: number): number {
  return RETRY_DELAYS_MS[Math.min(failures, RETRY_DELAYS_MS.length - 1)];
}

export interface TabSaveBody extends WorkspaceTabPersistenceSnapshot {
  closedTabIds?: string[];
  discardedDraftTabIds?: string[];
  knownTabIds: string[];
}

export interface SessionTabSaverOptions {
  /** An open tab shows the same thing as a stored one. */
  isSameTab: (open: SerializableWorkspaceTab, stored: SerializableWorkspaceTab) => boolean;
  /** Sends one save. Rejects as `authenticatedFetch` does. */
  send: (sessionId: string, body: TabSaveBody) => Promise<void>;
  /** The reason why the session's tabs are not saved has changed; null once a save has succeeded. */
  onProblem?: (sessionId: string, problem: TabSaveProblem | null) => void;
  /** The save of `tabs` has succeeded. */
  onSaved?: (sessionId: string, tabs: readonly SerializableWorkspaceTab[]) => void;
  /** A save has failed, for a reason other than an unknown session. */
  onFailure?: (sessionId: string, error: unknown) => void;
  /** The save of `tabs` was refused, and is not sent again. */
  onRefused?: (sessionId: string, tabs: readonly SerializableWorkspaceTab[]) => void;
  /** The server no longer has the session. `tabs` are the open ones, as this browser has them, and those out of view. */
  onDeleted?: (sessionId: string, tabs: readonly SerializableWorkspaceTab[]) => void;
}

interface SessionSaves {
  isReceived: boolean;
  isDeleted: boolean;
  pending: WorkspaceTabPersistenceSnapshot | null;
  closed: Set<string>;
  discarded: Set<string>;
  /** The stored tabs this window knows. */
  known: Set<string>;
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

/** The reason of a save that is not sent again. */
function refusalOf(error: unknown): TabSaveProblem {
  const code = problemOf(error)?.errorCode;
  if (isAuthFailure(error)) return 'sign-in';
  if (isApiError(error, 413)) return code === DRAFT_TOO_LARGE_CODE ? 'draft-too-large' : 'tabs-too-large';
  return code === TOO_MANY_TABS_CODE ? 'too-many-tabs' : 'refused';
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
        isDeleted: false,
        pending: null,
        closed: new Set(),
        discarded: new Set(),
        known: new Set(),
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
    session.isDeleted = false;
    session.storedDrafts.clear();
    this._rememberStored(session, stored);
    session.known = new Set(stored?.tabs.map((tab) => tab.id));
    // The server keeps a tab it returned without content by itself.
    session.unseen = visible ? (stored?.tabs ?? []).filter((tab) => !tab.state) : [];
    if (visible) this._separateUnseen(session, visible.tabs);
  }

  isReceived(sessionId: string): boolean {
    return this._sessions.get(sessionId)?.isReceived === true;
  }

  /** The server has said that it no longer has the session. */
  isDeleted(sessionId: string | null | undefined): boolean {
    return !!sessionId && this._sessions.get(sessionId)?.isDeleted === true;
  }

  /** Ids of closed tabs or discarded drafts wait for a save. */
  hasUnsentIds(sessionId: string): boolean {
    const session = this._sessions.get(sessionId);
    return !!session && session.closed.size + session.discarded.size > 0;
  }

  /** Save the open tabs shortly. This does nothing until the session's stored tabs were received, and for a deleted session. */
  save(sessionId: string, snapshot: WorkspaceTabPersistenceSnapshot): void {
    const session = this._of(sessionId);
    if (!session.isReceived || session.isDeleted) return;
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
    const known = [...session.known];
    session.pending = null;
    session.isSending = true;
    try {
      await this._options.send(sessionId, {
        ...snapshot,
        tabs,
        knownTabIds: known,
        ...(closed.length > 0 ? { closedTabIds: closed } : {}),
        ...(discarded.length > 0 ? { discardedDraftTabIds: discarded } : {}),
      });
      session.isSending = false;
      session.failures = 0;
      closed.forEach((id) => session.closed.delete(id));
      discarded.forEach((id) => session.discarded.delete(id));
      tabs.forEach((tab) => session.known.add(tab.id));
      this._rememberStored(session, { ...snapshot, tabs });
      this._options.onProblem?.(sessionId, null);
      this._options.onSaved?.(sessionId, tabs);
    } catch (error) {
      session.isSending = false;
      this._onFailure(sessionId, session, snapshot, error);
    }
    this._scheduleNext(sessionId, session);
  }

  /** Send what was asked for while a save was under way. */
  private _scheduleNext(sessionId: string, session: SessionSaves): void {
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
    if (isApiError(error, 404)) {
      // The server holds nothing for the session. Without one of the codes it may not know the session yet.
      session.storedDrafts.clear();
      if (NO_SESSION_CODES.includes(problemOf(error)?.errorCode)) {
        this._onDeleted(sessionId, session, session.pending ?? snapshot);
      }
      return;
    }
    this._options.onFailure?.(sessionId, error);
    if (!isTemporaryFault(error)) {
      this._options.onProblem?.(sessionId, refusalOf(error));
      this._options.onRefused?.(sessionId, snapshot.tabs);
      return;
    }
    if (session.pending) return;
    session.pending = snapshot;
    this._schedule(sessionId, session, retryDelay(session.failures));
    session.failures += 1;
  }

  private _onDeleted(sessionId: string, session: SessionSaves, snapshot: WorkspaceTabPersistenceSnapshot): void {
    const tabs = [...snapshot.tabs, ...session.unseen].filter((tab) => !session.closed.has(tab.id));
    session.isDeleted = true;
    session.pending = null;
    session.unseen = [];
    session.closed.clear();
    session.discarded.clear();
    this._clearTimer(session);
    this._options.onProblem?.(sessionId, null);
    this._options.onDeleted?.(sessionId, tabs);
  }

  /** The server holds the unsaved drafts of `snapshot`. */
  private _rememberStored(session: SessionSaves, snapshot: WorkspaceTabPersistenceSnapshot | null): void {
    for (const tab of snapshot?.tabs ?? []) {
      const html = unsavedDraftHtmlOf(tab.widgetType, tab.widgetData);
      if (html !== null && !session.closed.has(tab.id) && !session.discarded.has(tab.id)) session.storedDrafts.set(tab.id, html);
    }
  }
}
