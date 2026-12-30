/**
 * composeRunPersistence.ts — durable client-side persistence for the UNBOUND
 * "home-surface" Compose tab(s) and their in-flight review runs
 * (ai-advanced-capabilities-agreements-r1, UAT round-5 item #13).
 *
 * ── Why this exists (the exact gap it closes) ────────────────────────────────
 * WorkspacePane already persists+restores workspace tabs two ways (task 065 /
 * 025): a BFF `/tabs` store keyed on `chatSessionId`, and a localStorage anchor
 * (`tabAnchorKeyForContext`, `sprk_ai2_workspaceTabs__<entity>:<id>`) keyed on
 * the host `entityContext` (the bound Analysis/Matter record). BOTH miss the
 * owner's repro exactly:
 *   - The plain SpaarkeAi "home" surface (Daily Briefing → direct-Compose door)
 *     has NO `entityContext` → `tabAnchorKeyForContext` returns null → the local
 *     anchor never writes.
 *   - A direct-Compose session is UNBOUND → `chatSessionId` is null at tab-open
 *     time (it is lazily minted later by the DEF-10 register), so the BFF `/tabs`
 *     PATCH is skipped; and on cold reload the entityless base `chatSessionId`
 *     key does not restore it either. Net: the Compose tab is genuinely lost on
 *     return (confirmed cold-load analysis, 2026-08-04).
 *
 * ── Design (smallest honest version; §11 extend, don't invent) ───────────────
 * This layer persists ONLY the home-surface Compose tab(s) — the one surface the
 * two shipped mechanisms decline to cover — keyed on the SAME per-document
 * identity WorkspacePane already uses (`deriveComposeInstanceKey`), to a single
 * localStorage entry. It follows the EXISTING restore convention (localStorage,
 * the `sprk_ai2_*` key family) rather than sessionStorage, per the owner's own
 * conditional ("if the existing restore infra uses localStorage, follow ITS
 * convention") — and because localStorage reliably survives the code-page iframe
 * teardown/recreate that same-tab MDA navigation performs, where sessionStorage's
 * nested-browsing-context lifetime is ambiguous. Freshness + agency are bounded
 * by a TTL (hours, not days) + explicit-close removal; the schema is versioned +
 * additive.
 *
 * ── What an entry holds ──────────────────────────────────────────────────────
 * Ids and settings only (`sessionTabContentRules`), under the general title. The
 * text of an unsaved draft is the exception: it stays, whatever its age, until the
 * server has confirmed that it holds that text (not only the tab), the person closes the
 * tab, or it is saved as a document. A tab that was
 * opened with a drafted text or an upload, and in which the person typed, is kept with
 * its ids: the typed text stays in the editor's draft store, under
 * the id of the tab, and the editor shows it once the server has returned the source. Reading and
 * writing both apply this rule, so an older entry is reduced when it is read.
 * Each signed-in person has their own entry (`personalStorage`).
 *
 * The module is PURE (no React, no direct global reads except through the
 * injectable `Storage` param) so every branch is unit-testable in isolation.
 * WorkspacePane owns the `deriveComposeInstanceKey` derivation and the PaneEvent
 * wiring; this module owns only the storage shape + freshness/resumability rules.
 *
 * @see WorkspacePane.tsx — tabAnchorKeyForContext / deriveComposeInstanceKey /
 *      the persist-on-open, clear-on-close, cold-load restore + resume poll wiring
 * @see ChatEndpoints.ProjectComposeOutputs — GET /api/ai/chat/sessions/{id}/compose-outputs
 *      (the ledger the resume poll reads for findings)
 */

import type { SerializableWorkspaceTab } from './WorkspaceTabManager';
import { personalStorage } from '@spaarke/ui-components';
import { MAX_RETAINED_DRAFTS } from '@spaarke/compose-components/widgets/composeDraftStore';
import { distinctTabId } from './WorkspaceTabManager';
import type { OwnTextOf } from './localTabCopy';
import type { IsTextElsewhere } from './openTabClaims';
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

// ---------------------------------------------------------------------------
// Constants
// ---------------------------------------------------------------------------

/**
 * localStorage key for the home-surface Compose-tab snapshot. Namespaced under
 * the SAME `sprk_ai2_*` family as `AiSessionProvider.chatSessionKeyForContext`
 * (`sprk_ai2_chatSessionId`) and `tabAnchorKeyForContext`
 * (`sprk_ai2_workspaceTabs`). A single entityless key — the home surface has no
 * record to anchor on (that is precisely why the shipped anchors miss it).
 */
export const COMPOSE_RUN_STATE_STORAGE_KEY = 'sprk_ai2_composeRunState';

/** Schema version — bump only on a breaking shape change; unknown versions are ignored (treated as absent). */
export const COMPOSE_RUN_STATE_SCHEMA_VERSION = 1;

/**
 * Freshness guard. A persisted Compose tab older than this is dropped on read —
 * long enough to survive a normal work session's navigation (lunch, meetings),
 * short enough that yesterday's tab does not silently resurrect. 8 hours.
 */
export const COMPOSE_RUN_STATE_TTL_MS = 8 * 60 * 60 * 1000;

/**
 * A review run is only "resumable" (spinner + poll) if it was dispatched within
 * this window. The window must cover the WHOLE span from the client
 * `dispatchedAt` stamp until the review's findings are durably readable in the
 * compose-outputs ledger, in the worst case:
 *   - retrieval (1 embedding + 1 hybrid search, additive BEFORE the LLM): ~2–5s
 *   - the BFF's per-attempt OpenAI network timeout for the slow gpt-5 Reasoning
 *     review: 300s (the review call itself is measured at ~120–180s but can run
 *     to the 300s ceiling on a hard case)
 *   - ledger write + SSE tail: ~1–3s
 *   - client dispatch→server-start latency + the resume poll's own 5s
 *     granularity + client/server clock skew between the `dispatchedAt` stamp
 *     and the server LLM window: several more seconds
 * That sums to ~310–320s of genuinely-live time. The prior 330s left only ~15s
 * of margin over that ceiling — too thin once retrieval is counted as ADDITIVE
 * to the 300s timeout (retrieval runs, THEN the up-to-300s completion). 420s
 * (UAT round-6 item #15a) gives a comfortable margin that absorbs a slow
 * retrieval + clock skew + realistic return-navigation latency while staying far
 * under the 8h TTL and the explicit-close agency bound. A ~2–3min Thorough run
 * (the owner's repro) sits comfortably inside it. Past this window a run that
 * produced nothing is assumed dead — we clear the flag and show only the
 * document (findings, if any, still materialize on a later open via FR-16
 * durable recall on the reopened tab's mount-materialize).
 */
export const COMPOSE_RUN_IN_FLIGHT_MAX_MS = 420_000;

// ---------------------------------------------------------------------------
// Types
// ---------------------------------------------------------------------------

/** In-flight review-run metadata carried alongside a persisted Compose tab. */
export interface PersistedComposeRun {
  /** True while a review dispatched from this tab is believed to still be executing server-side. */
  inFlight: boolean;
  /** Epoch ms when the run started (the young-run guard reads this — see COMPOSE_RUN_IN_FLIGHT_MAX_MS). */
  dispatchedAt: number;
}

/** One persisted home-surface Compose tab — everything needed to remount + resume it. */
export interface PersistedComposeTab {
  /** Per-document identity (WorkspacePane.deriveComposeInstanceKey) — the upsert/remove/dedupe key. */
  instanceKey: string;
  /** Always 'compose' — the Direct widget type this remounts as. */
  widgetType: 'compose';
  /** The tab's remount-essential `widgetData` (the `{ compose: {...} }` seed + hoisted `filename`). */
  widgetData: unknown;
  /** Human-readable tab label. */
  displayName: string;
  /** Epoch ms of the last write — the TTL freshness anchor. */
  savedAt: number;
  /**
   * The chat≡document session id to (a) resume the document on reopen
   * (`composeSessionId` → `initialSessionId` → BFF Load `?sessionId=`) so FR-16
   * durable recall re-materializes completed findings, and (b) poll
   * compose-outputs on for the still-running case. Absent when no session was
   * minted yet (no review ran) — the tab still restores the document.
   */
  sessionId?: string;
  /** The id of the tab. The text that was typed in the tab is found under it. */
  tabId?: string;
  /** The draft text in `widgetData` was typed in the tab: the editor's draft store can have a newer one under the id of the tab. */
  isTextHere?: true;
  /** In-flight review metadata; absent when no review was dispatched from this tab. */
  run?: PersistedComposeRun;
}

/** The versioned localStorage envelope. */
export interface ComposeRunPersistenceSnapshot {
  version: number;
  tabs: PersistedComposeTab[];
}

/** Minimal Storage surface (localStorage in production; an in-memory double in tests). */
export interface StorageLike {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
  removeItem(key: string): void;
}

/** The client projection of one `GET .../compose-outputs` ledger entry (camelCased by the BFF). */
export interface ComposeLedgerOutputLike {
  key?: string;
  bindingId?: string;
  turn?: number;
  disposition?: string;
  payload?: unknown;
  /** Set when the server returns the entry without its payload: not available to the person, or not loaded just now. */
  state?: 'unavailable' | 'try-again';
}

// ---------------------------------------------------------------------------
// Storage access (best-effort — mirrors WorkspacePane.readLocalTabSnapshot)
// ---------------------------------------------------------------------------

function resolveStorage(storage?: StorageLike): StorageLike | null {
  if (storage) return storage;
  keepOnlyDrafts(COMPOSE_RUN_STATE_STORAGE_KEY, draftEntriesOf);
  return personalStorage();
}

/** The stored snapshot `raw`, which names no person, with its unsaved drafts only, or null when it has none or they are too old. */
function draftEntriesOf(raw: string, now: number): ComposeRunPersistenceSnapshot | null {
  let parsed: ComposeRunPersistenceSnapshot | null;
  try {
    parsed = JSON.parse(raw) as ComposeRunPersistenceSnapshot | null;
  } catch {
    return null;
  }
  if (!Array.isArray(parsed?.tabs)) return null;
  const drafts = (parsed.tabs as readonly (PersistedComposeTab | null)[])
    .filter((entry): entry is PersistedComposeTab => !!entry && draftHtmlOfEntry(entry) !== null)
    .map((entry) => ({ ...entry, savedAt: firstSeenAt(entry.savedAt, now) }))
    .filter((entry) => !isUnnamedDraftExpired(entry.savedAt, now));
  const tabs = reduceEntries(drafts);
  return tabs.length > 0 ? { version: parsed.version, tabs } : null;
}

/**
 * Read + validate + TTL-prune the persisted snapshot. Returns a snapshot whose
 * `tabs` are all FRESH (savedAt within TTL), or null when absent/unparseable/
 * wrong-version/empty. Never throws.
 */
export function readComposeRunState(
  now: number,
  storage?: StorageLike,
  ttlMs: number = COMPOSE_RUN_STATE_TTL_MS
): ComposeRunPersistenceSnapshot | null {
  const store = resolveStorage(storage);
  if (!store) return null;
  let raw: string | null = null;
  try {
    raw = store.getItem(COMPOSE_RUN_STATE_STORAGE_KEY);
  } catch {
    return null;
  }
  if (!raw) return null;
  let parsed: ComposeRunPersistenceSnapshot;
  try {
    parsed = JSON.parse(raw) as ComposeRunPersistenceSnapshot;
  } catch {
    return null;
  }
  if (!parsed || parsed.version !== COMPOSE_RUN_STATE_SCHEMA_VERSION || !Array.isArray(parsed.tabs)) {
    return null;
  }
  const fresh = pruneExpiredTabs(parsed.tabs, now, ttlMs);
  if (fresh.length === 0) return null;
  const reduced: ComposeRunPersistenceSnapshot = { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs: reduceEntries(fresh) };
  if (JSON.stringify(reduced) !== raw) writeComposeRunState(reduced, store);
  return reduced.tabs.length > 0 ? reduced : null;
}

const DRAFT_TAB_KEY_PREFIX = 'draft-tab:';

/** The `instanceKey` of a tab that holds an unsaved draft: the draft has no id of its own, so the tab's id stands for it. */
export function draftTabKey(tabId: string): string {
  return `${DRAFT_TAB_KEY_PREFIX}${tabId}`;
}

/** The entry stands for one tab with unsaved text, and not for a document. */
export function isTabEntry(entry: PersistedComposeTab): boolean {
  return entry.instanceKey.startsWith(DRAFT_TAB_KEY_PREFIX);
}

/** The tab id in a {@link draftTabKey}. */
export function tabIdOfDraftKey(instanceKey: string): string {
  return instanceKey.slice(DRAFT_TAB_KEY_PREFIX.length);
}

/** The unsaved draft text of an entry, or null. */
export function draftHtmlOfEntry(entry: PersistedComposeTab): string | null {
  return unsavedDraftHtmlOf('compose', entry.widgetData);
}

/** A tab with unsaved text. `isTextHere`: see {@link PersistedComposeTab.isTextHere}. */
export type TabWithText = SerializableWorkspaceTab & { isTextHere?: true };

/**
 * The entries of tabs with unsaved text, as tabs to open in session `sessionId`. A text belongs to the session it was opened in, if
 * there was one: that session can be about another Analysis than the current one.
 */
export function draftTabsOf(
  snapshot: ComposeRunPersistenceSnapshot | null,
  sessionId: string | null | undefined
): TabWithText[] {
  return (snapshot?.tabs ?? [])
    .filter(entry => isTabEntry(entry) && (!entry.sessionId || entry.sessionId === sessionId))
    .map(entry => ({
      id: tabIdOfDraftKey(entry.instanceKey),
      widgetType: entry.widgetType,
      widgetData: entry.widgetData,
      displayName: entry.displayName,
      ...(entry.isTextHere ? { isTextHere: entry.isTextHere } : {}),
    }));
}

/** The entries as they may be stored. An entry that names nothing to open is left out. */
function reduceEntries(entries: readonly PersistedComposeTab[]): PersistedComposeTab[] {
  return entries.flatMap((entry, index) => {
    if (typeof entry.instanceKey !== 'string') return [];
    const html = draftHtmlOfEntry(entry);
    const ids = reduceTabData('compose', entry.widgetData);
    if (html === null && (ids === null || entry.instanceKey.startsWith('name:'))) return [];
    return [
      {
        instanceKey:
          html !== null && !entry.instanceKey.startsWith(DRAFT_TAB_KEY_PREFIX)
            ? draftTabKey(`wstab-${entry.savedAt + index}-compose`)
            : entry.instanceKey,
        widgetType: 'compose' as const,
        widgetData: html === null ? ids : withDraftHtml(ids, html),
        displayName: generalTitleOf('compose') ?? 'Compose',
        savedAt: entry.savedAt,
        ...(entry.sessionId ? { sessionId: entry.sessionId } : {}),
        ...(typeof entry.tabId === 'string' ? { tabId: entry.tabId } : {}),
        ...(html !== null && entry.isTextHere === true ? { isTextHere: true as const } : {}),
        ...(entry.run ? { run: { inFlight: entry.run.inFlight, dispatchedAt: entry.run.dispatchedAt } } : {}),
      },
    ];
  });
}

/** Persist a snapshot (best-effort — swallows quota/security errors). Empty snapshots remove the key. */
export function writeComposeRunState(
  snapshot: ComposeRunPersistenceSnapshot | null,
  storage?: StorageLike
): void {
  const store = resolveStorage(storage);
  if (!store) return;
  try {
    const tabs = reduceEntries(snapshot?.tabs ?? []);
    if (!snapshot || tabs.length === 0) {
      store.removeItem(COMPOSE_RUN_STATE_STORAGE_KEY);
      return;
    }
    store.setItem(COMPOSE_RUN_STATE_STORAGE_KEY, JSON.stringify({ version: snapshot.version, tabs }));
  } catch {
    /* best-effort only */
  }
}

/**
 * Change what is stored. Every change goes through here, so that the text of a tab this window does not have
 * (`isTextElsewhere`) stays named, whatever `change` does. Of the entries of tabs with text, the newest ones stay, as many as the
 * editor's draft store keeps, and those of the tabs that are open in this window (`isOpenHere`).
 */
export function changeComposeRunState(
  change: (snapshot: ComposeRunPersistenceSnapshot | null) => ComposeRunPersistenceSnapshot | null,
  isTextElsewhere: IsTextElsewhere,
  now: number,
  storage?: StorageLike,
  isOpenHere: (tabId: string) => boolean = () => false
): void {
  const before = readComposeRunState(now, storage);
  const after = change(before);
  if (after === before) return;
  const next = keepTextElsewhere(before, after, isTextElsewhere);
  writeComposeRunState({ ...next, tabs: withoutOldText(next.tabs, isOpenHere) }, storage);
}

// ---------------------------------------------------------------------------
// Pure snapshot transforms
// ---------------------------------------------------------------------------

/**
 * `after`, with every text of `before` that is elsewhere. Its tab entry stays in the session it is kept for, and only another text of
 * the tab replaces the one in it. The entry of a drafted answer or an upload is the entry of that document, and may go to another tab:
 * the tab with the text then gets a tab entry. An answer without typed text keeps no entry beside that of the other window: nothing
 * of the person is lost with it.
 */
function keepTextElsewhere(
  before: ComposeRunPersistenceSnapshot | null,
  after: ComposeRunPersistenceSnapshot | null,
  isTextElsewhere: IsTextElsewhere
): ComposeRunPersistenceSnapshot {
  const tabs = [...(after?.tabs ?? [])];
  const entries = before?.tabs ?? [];
  for (const entry of [...entries.filter(isTabEntry), ...entries.filter(other => !isTabEntry(other))]) {
    const isKept = isTabEntry(entry);
    const id = isKept ? tabIdOfDraftKey(entry.instanceKey) : entry.tabId;
    const html = draftHtmlOfEntry(entry);
    if (!id || (!isKept && !ledgerSessionOf(entry.widgetData) && !uploadSessionOf(entry.widgetData))) continue;
    if (!isTextElsewhere({ id, sessionId: entry.sessionId, html, isKept })) continue;
    const index = tabs.findIndex(({ instanceKey }) => instanceKey === draftTabKey(id));
    if (isKept && index < 0) {
      tabs.push(entry);
    } else if (isKept) {
      const next = tabs[index];
      tabs[index] = html !== null && draftHtmlOfEntry(next) === null ? entry : { ...next, sessionId: entry.sessionId };
    } else if (index < 0 && !tabs.some(({ instanceKey, tabId }) => instanceKey === entry.instanceKey && tabId === id)) {
      tabs.push({ ...entry, instanceKey: draftTabKey(id), tabId: undefined, run: undefined });
    }
  }
  return { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs };
}

/** `tabs` without the entries of tabs with text beyond the {@link MAX_RETAINED_DRAFTS} newest, except those of open tabs. */
function withoutOldText(
  tabs: PersistedComposeTab[],
  isOpenHere: (tabId: string) => boolean
): PersistedComposeTab[] {
  const old = tabs
    .filter(isTabEntry)
    .sort((a, b) => b.savedAt - a.savedAt)
    .slice(MAX_RETAINED_DRAFTS)
    .filter(entry => !isOpenHere(tabIdOfDraftKey(entry.instanceKey)));
  return tabs.filter(entry => !old.includes(entry));
}

/**
 * Drop tabs whose `savedAt` is older than `now - ttlMs` (also drops malformed savedAt). The entry of a tab with unsaved
 * text is kept whatever its age: nothing else names that text.
 */
export function pruneExpiredTabs(
  tabs: readonly PersistedComposeTab[],
  now: number,
  ttlMs: number = COMPOSE_RUN_STATE_TTL_MS
): PersistedComposeTab[] {
  return tabs.filter(
    t =>
      typeof t.savedAt === 'number' &&
      Number.isFinite(t.savedAt) &&
      (now - t.savedAt <= ttlMs || draftHtmlOfEntry(t) !== null || isTabEntry(t))
  );
}

/**
 * Upsert one Compose tab by `instanceKey`. Merges over any prior entry:
 * `widgetData`/`displayName`/`savedAt` always take the new value; `sessionId`
 * and `run` are PRESERVED from the prior entry when the incoming value is
 * undefined (so a plain persist-on-open never wipes a session/run captured
 * later). The entry of a tab with unsaved text belongs to the session it was written
 * for, or to none. Returns a NEW snapshot (never mutates the input).
 */
export function upsertPersistedComposeTab(
  prev: ComposeRunPersistenceSnapshot | null,
  next: PersistedComposeTab
): ComposeRunPersistenceSnapshot {
  const prevTabs = prev?.tabs ?? [];
  const existing = prevTabs.find(t => t.instanceKey === next.instanceKey);
  const merged: PersistedComposeTab = {
    ...next,
    sessionId: next.sessionId ?? (isTabEntry(next) ? undefined : existing?.sessionId),
    tabId: next.tabId ?? existing?.tabId,
    run: next.run ?? existing?.run,
  };
  const tabs = existing
    ? prevTabs.map(t => (t.instanceKey === next.instanceKey ? merged : t))
    : [...prevTabs, merged];
  return { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs };
}

/** Remove one Compose tab by `instanceKey` (explicit-close agency). Returns a new snapshot (or null when empty). */
export function removePersistedComposeTab(
  prev: ComposeRunPersistenceSnapshot | null,
  instanceKey: string
): ComposeRunPersistenceSnapshot | null {
  const prevTabs = prev?.tabs ?? [];
  const tabs = prevTabs.filter(t => t.instanceKey !== instanceKey);
  if (tabs.length === 0) return null;
  return { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs };
}

/** The tab with the entry `fromKey` now shows `widgetData`, whose key is `toKey`: move its entry, with its session and run. */
export function movePersistedComposeTab(
  prev: ComposeRunPersistenceSnapshot | null,
  fromKey: string,
  toKey: string | undefined,
  widgetData: unknown
): ComposeRunPersistenceSnapshot | null {
  const entry = prev?.tabs.find(t => t.instanceKey === fromKey);
  const rest = removePersistedComposeTab(prev, fromKey);
  return entry && toKey ? upsertPersistedComposeTab(rest, { ...entry, instanceKey: toKey, widgetData }) : rest;
}

/**
 * The server does not return session `sessionId` to the person any more: of its entries, only a text of the person's own
 * (`ownTextOf`) stays, with nothing else than that text. What was opened from a drafted answer or an upload of the session goes,
 * with what was typed in it, and so does every other entry of the session. An entry with a drafted answer or an upload of another
 * session stays as it is: the server is asked for that one.
 */
export function keepOwnTextOfLostSession(
  prev: ComposeRunPersistenceSnapshot | null,
  sessionId: string,
  ownTextOf: OwnTextOf
): ComposeRunPersistenceSnapshot | null {
  const tabs = (prev?.tabs ?? []).flatMap((entry): PersistedComposeTab[] => {
    const isFromSession = isOpenedFrom(entry.widgetData, sessionId);
    const isFromOther = !!ledgerSessionOf(entry.widgetData) || !!uploadSessionOf(entry.widgetData);
    if (!isFromSession && (isFromOther || entry.sessionId !== sessionId)) return [entry];
    if (isFromSession || !isTabEntry(entry)) return [];
    const html = ownTextOf({ ...entry, id: tabIdOfDraftKey(entry.instanceKey) });
    if (html === null) return [];
    const { tabId: _tabId, run: _run, ...own } = entry;
    return [{ ...own, widgetData: withDraftHtml(null, html), displayName: generalTitleOf('compose') ?? 'Compose' }];
  });
  return tabs.length === 0 ? null : { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs };
}

/**
 * Remove the entries whose draft text the server has confirmed for session `sessionId`: it returns that tab with the session. An
 * entry of another session stays, and one without a session unless this window has the tab open.
 */
export function removeStoredDrafts(
  prev: ComposeRunPersistenceSnapshot | null,
  isStored: (tabId: string, html: string) => boolean,
  sessionId: string,
  isOpenHere: (tabId: string) => boolean
): ComposeRunPersistenceSnapshot | null {
  const isStoredDraft = (entry: PersistedComposeTab): boolean => {
    const html = draftHtmlOfEntry(entry);
    const tabId = tabIdOfDraftKey(entry.instanceKey);
    return html !== null && (entry.sessionId ? entry.sessionId === sessionId : isOpenHere(tabId)) && isStored(tabId, html);
  };
  const tabs = (prev?.tabs ?? []).filter(entry => !isStoredDraft(entry));
  return tabs.length === 0 ? null : { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs };
}

/**
 * Remove the entries of the tabs `tabIds`, which are open in session `sessionId`, or without one, now. An id that is the same tab in
 * every session loses its entry whatever session that names; another id only the entry for this one.
 */
export function removeDraftsOfTabs(
  prev: ComposeRunPersistenceSnapshot | null,
  sessionId: string | undefined,
  tabIds: readonly string[]
): ComposeRunPersistenceSnapshot | null {
  const keys = new Set(tabIds.map(draftTabKey));
  const isOfTab = (entry: PersistedComposeTab): boolean =>
    keys.has(entry.instanceKey) &&
    (entry.sessionId === sessionId || distinctTabId(tabIdOfDraftKey(entry.instanceKey), null) !== null);
  const tabs = (prev?.tabs ?? []).filter(entry => !isOfTab(entry));
  return tabs.length === 0 ? null : { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs };
}

/** Keep the tabs `drafts`, each with its unsaved text or its ids, for session `sessionId` or, without one, for any session. */
export function keepDraftsOfSession(
  prev: ComposeRunPersistenceSnapshot | null,
  drafts: readonly TabWithText[],
  now: number,
  sessionId?: string
): ComposeRunPersistenceSnapshot {
  return drafts.reduce<ComposeRunPersistenceSnapshot>(
    (snapshot, tab) =>
      upsertPersistedComposeTab(snapshot, {
        instanceKey: draftTabKey(tab.id),
        widgetType: 'compose',
        widgetData: tab.widgetData,
        displayName: tab.displayName,
        savedAt: now,
        sessionId,
        isTextHere: tab.isTextHere,
      }),
    { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs: prev?.tabs ?? [] }
  );
}

/**
 * Session `sessionId` was deleted: keep `drafts`, and take the session off every entry of it, so that any session opens them. What
 * was opened from the ledger of that session cannot be loaded any more, so its entries go. A tab with text that is kept for another
 * session stays there: the text can be the person's own.
 */
export function keepDraftsOfDeletedSession(
  prev: ComposeRunPersistenceSnapshot | null,
  sessionId: string,
  drafts: readonly TabWithText[],
  now: number
): ComposeRunPersistenceSnapshot {
  const tabs = (prev?.tabs ?? [])
    .filter(
      entry =>
        ledgerSessionOf(entry.widgetData) !== sessionId || (isTabEntry(entry) && entry.sessionId !== sessionId)
    )
    .map(entry => (entry.sessionId === sessionId ? { ...entry, sessionId: undefined } : entry));
  return keepDraftsOfSession({ version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs }, drafts, now);
}

/** Mark a tab's review run in-flight (persist-on-run-start). No-op when the tab is absent. */
export function markRunInFlight(
  prev: ComposeRunPersistenceSnapshot | null,
  instanceKey: string,
  run: PersistedComposeRun,
  sessionId?: string
): ComposeRunPersistenceSnapshot | null {
  const prevTabs = prev?.tabs ?? [];
  if (!prevTabs.some(t => t.instanceKey === instanceKey)) return prev ?? null;
  const tabs = prevTabs.map(t =>
    t.instanceKey === instanceKey
      ? { ...t, run, sessionId: sessionId ?? t.sessionId, savedAt: run.dispatchedAt }
      : t
  );
  return { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs };
}

/** Clear a tab's in-flight flag (run reached a terminal state / TTL). Keeps the tab + its session. */
export function clearRunInFlight(
  prev: ComposeRunPersistenceSnapshot | null,
  instanceKey: string
): ComposeRunPersistenceSnapshot | null {
  const prevTabs = prev?.tabs ?? [];
  if (!prevTabs.some(t => t.instanceKey === instanceKey && t.run?.inFlight)) return prev ?? null;
  const tabs = prevTabs.map(t =>
    t.instanceKey === instanceKey && t.run
      ? { ...t, run: { ...t.run, inFlight: false } }
      : t
  );
  return { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs };
}

/**
 * Clear the in-flight flag for EVERY tab whose captured `sessionId` matches
 * (UAT round-6 item #15a — clear-on-completion). The dispatch-time stamp keys a
 * run to the ACTIVE Compose tab, but a review can COMPLETE while the user has
 * switched to a different workspace tab (the "Continue working in background"
 * case), so completion clearing keys on the SESSION the completion event carries
 * (`compose_advisory_comments.sessionId`) rather than the currently-active tab.
 * No-op (returns the input unchanged) when `sessionId` is falsy or no in-flight
 * tab matches. Never mutates the input.
 */
export function clearRunInFlightBySession(
  prev: ComposeRunPersistenceSnapshot | null,
  sessionId: string | undefined
): ComposeRunPersistenceSnapshot | null {
  const prevTabs = prev?.tabs ?? [];
  if (!sessionId) return prev ?? null;
  if (!prevTabs.some(t => t.sessionId === sessionId && t.run?.inFlight)) return prev ?? null;
  const tabs = prevTabs.map(t =>
    t.sessionId === sessionId && t.run ? { ...t, run: { ...t.run, inFlight: false } } : t
  );
  return { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs };
}

// ---------------------------------------------------------------------------
// Resumability + findings detection
// ---------------------------------------------------------------------------

/** True when a persisted run is in-flight AND young enough to still be executing (spinner + poll window). */
export function isRunResumable(
  run: PersistedComposeRun | undefined,
  now: number,
  maxMs: number = COMPOSE_RUN_IN_FLIGHT_MAX_MS
): boolean {
  if (!run || !run.inFlight) return false;
  if (typeof run.dispatchedAt !== 'number' || !Number.isFinite(run.dispatchedAt)) return false;
  return now - run.dispatchedAt < maxMs;
}

function asRecord(value: unknown): Record<string, unknown> | null {
  return value !== null && typeof value === 'object' && !Array.isArray(value)
    ? (value as Record<string, unknown>)
    : null;
}

/**
 * From a `GET .../compose-outputs` array, return the LATEST review-findings
 * payload (`{ overallRisk, flaggedSections[] }`) or null. "Findings-shaped" =
 * a `flaggedSections` array (the SAME structural discriminant
 * `isNdaReviewResult` + `isFindingsShapedComposeOutput` use). Picks the highest
 * `turn` so a Thorough rerun supersedes an earlier Quick scan. A findings entry
 * with an EMPTY `flaggedSections` array is a valid "clean review" completion and
 * is returned (its `flaggedSections.length === 0`); callers decide what to do.
 */
export function findLatestFindingsPayload(
  composeOutputs: readonly ComposeLedgerOutputLike[] | null | undefined
): { overallRisk: string; flaggedSections: unknown[] } | null {
  if (!Array.isArray(composeOutputs)) return null;
  let best: { overallRisk: string; flaggedSections: unknown[]; turn: number } | null = null;
  for (const o of composeOutputs) {
    if (o?.disposition !== 'compose') continue;
    const payload = asRecord(o.payload);
    if (!payload) continue;
    if (!Array.isArray(payload.flaggedSections)) continue;
    if (typeof payload.overallRisk !== 'string') continue;
    const turn = typeof o.turn === 'number' ? o.turn : 0;
    if (!best || turn >= best.turn) {
      best = { overallRisk: payload.overallRisk, flaggedSections: payload.flaggedSections as unknown[], turn };
    }
  }
  if (!best) return null;
  return { overallRisk: best.overallRisk, flaggedSections: best.flaggedSections };
}

/** True when the compose-outputs ledger already carries a completed review (findings-shaped payload present). */
export function hasFindings(
  composeOutputs: readonly ComposeLedgerOutputLike[] | null | undefined
): boolean {
  return findLatestFindingsPayload(composeOutputs) !== null;
}

/**
 * Thread a resumed session id into a persisted Compose seed as
 * `compose.composeSessionId` so `ComposeDirectWidget` forwards it as
 * `initialSessionId` (→ BFF Load `?sessionId=` resume → FR-16 recall). Returns a
 * shallow clone; leaves the seed untouched when no session id or no `compose`
 * object is present. Never mutates the input.
 */
export function withComposeSessionId(widgetData: unknown, sessionId: string | undefined): unknown {
  if (!sessionId) return widgetData;
  const wd = asRecord(widgetData);
  if (!wd) return widgetData;
  const compose = asRecord(wd.compose);
  if (!compose) return widgetData;
  return { ...wd, compose: { ...compose, composeSessionId: sessionId } };
}
