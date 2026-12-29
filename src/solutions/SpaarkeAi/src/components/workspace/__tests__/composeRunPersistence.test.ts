/**
 * composeRunPersistence — pure-module unit tests (UAT round-5 item #13).
 *
 * Covers the storage-shape + freshness/resumability rules that back the
 * home-surface Compose-tab persistence + resume: read/validate/prune, upsert
 * (merge semantics), remove (explicit-close agency), run-in-flight mark/clear,
 * TTL + young-run guards, findings detection, and the composeSessionId seed
 * injection.
 */

import {
  changeComposeRunState,
  draftHtmlOfEntry,
  draftTabKey,
  draftTabsOf,
  keepDraftsOfDeletedSession,
  removeDraftsOfTabs,
  removeStoredDrafts,
  tabIdOfDraftKey,
  COMPOSE_RUN_STATE_STORAGE_KEY,
  COMPOSE_RUN_STATE_SCHEMA_VERSION,
  COMPOSE_RUN_STATE_TTL_MS,
  COMPOSE_RUN_IN_FLIGHT_MAX_MS,
  readComposeRunState,
  writeComposeRunState,
  pruneExpiredTabs,
  upsertPersistedComposeTab,
  removePersistedComposeTab,
  markRunInFlight,
  clearRunInFlight,
  clearRunInFlightBySession,
  isRunResumable,
  findLatestFindingsPayload,
  hasFindings,
  withComposeSessionId,
  type StorageLike,
  type PersistedComposeTab,
  type ComposeRunPersistenceSnapshot,
  type ComposeLedgerOutputLike,
} from '../composeRunPersistence';
import { MAX_RETAINED_DRAFTS } from '@spaarke/compose-components/widgets/composeDraftStore';

// ---------------------------------------------------------------------------
// In-memory Storage double
// ---------------------------------------------------------------------------

function makeStorage(seed?: Record<string, string>): StorageLike & { map: Map<string, string> } {
  const map = new Map<string, string>(Object.entries(seed ?? {}));
  return {
    map,
    getItem: (k: string) => (map.has(k) ? (map.get(k) as string) : null),
    setItem: (k: string, v: string) => {
      map.set(k, v);
    },
    removeItem: (k: string) => {
      map.delete(k);
    },
  };
}

function tab(overrides: Partial<PersistedComposeTab> = {}): PersistedComposeTab {
  return {
    instanceKey: 'upload:11111111-1111-4111-8111-111111111111',
    widgetType: 'compose',
    widgetData: { compose: { upload: { sessionId: '22222222-2222-4222-8222-222222222222', sessionFileId: '11111111-1111-4111-8111-111111111111' }, fileName: 'NDA.docx' } },
    displayName: 'NDA.docx',
    savedAt: 1_000,
    ...overrides,
  };
}

const NOW = 10_000_000;

// ---------------------------------------------------------------------------
// read / write round-trip + validation
// ---------------------------------------------------------------------------

describe('readComposeRunState / writeComposeRunState', () => {
  it('round-trips a fresh snapshot', () => {
    const store = makeStorage();
    const snap: ComposeRunPersistenceSnapshot = {
      version: COMPOSE_RUN_STATE_SCHEMA_VERSION,
      tabs: [tab({ savedAt: NOW })],
    };
    writeComposeRunState(snap, store);
    expect(store.map.has(COMPOSE_RUN_STATE_STORAGE_KEY)).toBe(true);
    const read = readComposeRunState(NOW, store);
    expect(read).not.toBeNull();
    expect(read?.tabs).toHaveLength(1);
    expect(read?.tabs[0].instanceKey).toBe('upload:11111111-1111-4111-8111-111111111111');
  });

  it('returns null when nothing is stored', () => {
    expect(readComposeRunState(NOW, makeStorage())).toBeNull();
  });

  it('returns null for unparseable JSON', () => {
    const store = makeStorage({ [COMPOSE_RUN_STATE_STORAGE_KEY]: '{not json' });
    expect(readComposeRunState(NOW, store)).toBeNull();
  });

  it('ignores an unknown schema version (forward/backward incompat)', () => {
    const store = makeStorage({
      [COMPOSE_RUN_STATE_STORAGE_KEY]: JSON.stringify({ version: 999, tabs: [tab({ savedAt: NOW })] }),
    });
    expect(readComposeRunState(NOW, store)).toBeNull();
  });

  it('writing an empty/null snapshot REMOVES the key', () => {
    const store = makeStorage({ [COMPOSE_RUN_STATE_STORAGE_KEY]: JSON.stringify({ version: 1, tabs: [tab()] }) });
    writeComposeRunState(null, store);
    expect(store.map.has(COMPOSE_RUN_STATE_STORAGE_KEY)).toBe(false);
    writeComposeRunState({ version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs: [] }, store);
    expect(store.map.has(COMPOSE_RUN_STATE_STORAGE_KEY)).toBe(false);
  });
});

// ---------------------------------------------------------------------------
// TTL pruning
// ---------------------------------------------------------------------------

describe('pruneExpiredTabs / TTL on read', () => {
  it('drops tabs older than the TTL and keeps fresh ones', () => {
    const fresh = tab({ instanceKey: 'upload:fresh', savedAt: NOW - 1000 });
    const stale = tab({ instanceKey: 'upload:stale', savedAt: NOW - COMPOSE_RUN_STATE_TTL_MS - 1 });
    const kept = pruneExpiredTabs([fresh, stale], NOW);
    expect(kept.map(t => t.instanceKey)).toEqual(['upload:fresh']);
  });

  it('readComposeRunState returns null when EVERY tab is expired', () => {
    const store = makeStorage();
    writeComposeRunState(
      { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs: [tab({ savedAt: NOW - COMPOSE_RUN_STATE_TTL_MS - 5 })] },
      store
    );
    expect(readComposeRunState(NOW, store)).toBeNull();
  });

  it('a tab exactly at the TTL boundary is kept (<=)', () => {
    const boundary = tab({ savedAt: NOW - COMPOSE_RUN_STATE_TTL_MS });
    expect(pruneExpiredTabs([boundary], NOW)).toHaveLength(1);
  });
});

// ---------------------------------------------------------------------------
// upsert merge semantics
// ---------------------------------------------------------------------------

describe('upsertPersistedComposeTab', () => {
  it('adds a new tab when the key is absent', () => {
    const out = upsertPersistedComposeTab(null, tab());
    expect(out.tabs).toHaveLength(1);
    expect(out.version).toBe(COMPOSE_RUN_STATE_SCHEMA_VERSION);
  });

  it('replaces widgetData/displayName/savedAt but PRESERVES prior run + sessionId when new is undefined', () => {
    const prior: ComposeRunPersistenceSnapshot = {
      version: COMPOSE_RUN_STATE_SCHEMA_VERSION,
      tabs: [tab({ sessionId: 'sess-keep', run: { inFlight: true, dispatchedAt: 42 }, savedAt: 1 })],
    };
    const out = upsertPersistedComposeTab(prior, {
      instanceKey: 'upload:11111111-1111-4111-8111-111111111111',
      widgetType: 'compose',
      widgetData: { compose: { upload: { sessionFileId: 'file-1' } }, filename: 'renamed.docx' },
      displayName: 'renamed.docx',
      savedAt: 500,
      // sessionId + run intentionally omitted (a plain persist-on-open)
    });
    expect(out.tabs).toHaveLength(1);
    expect(out.tabs[0].displayName).toBe('renamed.docx');
    expect(out.tabs[0].savedAt).toBe(500);
    expect(out.tabs[0].sessionId).toBe('sess-keep'); // preserved
    expect(out.tabs[0].run).toEqual({ inFlight: true, dispatchedAt: 42 }); // preserved
  });

  it('a new run/sessionId OVERRIDES the prior', () => {
    const prior: ComposeRunPersistenceSnapshot = {
      version: COMPOSE_RUN_STATE_SCHEMA_VERSION,
      tabs: [tab({ sessionId: 'old', run: { inFlight: false, dispatchedAt: 1 } })],
    };
    const out = upsertPersistedComposeTab(prior, tab({ sessionId: 'new', run: { inFlight: true, dispatchedAt: 99 } }));
    expect(out.tabs[0].sessionId).toBe('new');
    expect(out.tabs[0].run).toEqual({ inFlight: true, dispatchedAt: 99 });
  });

  it('does not mutate the input snapshot', () => {
    const prior: ComposeRunPersistenceSnapshot = { version: 1, tabs: [tab()] };
    const snapshotBefore = JSON.stringify(prior);
    upsertPersistedComposeTab(prior, tab({ instanceKey: 'upload:file-2' }));
    expect(JSON.stringify(prior)).toBe(snapshotBefore);
  });

  it('supports multiple distinct Compose tabs additively', () => {
    let snap = upsertPersistedComposeTab(null, tab({ instanceKey: 'upload:a' }));
    snap = upsertPersistedComposeTab(snap, tab({ instanceKey: 'stored:b' }));
    expect(snap.tabs.map(t => t.instanceKey).sort()).toEqual(['stored:b', 'upload:a']);
  });
});

// ---------------------------------------------------------------------------
// remove (explicit-close agency)
// ---------------------------------------------------------------------------

describe('removePersistedComposeTab', () => {
  it('removes the matching key and returns null when the set becomes empty', () => {
    const prior: ComposeRunPersistenceSnapshot = { version: 1, tabs: [tab({ instanceKey: 'upload:only' })] };
    expect(removePersistedComposeTab(prior, 'upload:only')).toBeNull();
  });

  it('keeps other tabs', () => {
    const prior: ComposeRunPersistenceSnapshot = {
      version: 1,
      tabs: [tab({ instanceKey: 'upload:a' }), tab({ instanceKey: 'upload:b' })],
    };
    const out = removePersistedComposeTab(prior, 'upload:a');
    expect(out?.tabs.map(t => t.instanceKey)).toEqual(['upload:b']);
  });

  it('is a no-op-shaped null when prev is null', () => {
    expect(removePersistedComposeTab(null, 'x')).toBeNull();
  });
});

// ---------------------------------------------------------------------------
// run mark / clear + resumability
// ---------------------------------------------------------------------------

describe('markRunInFlight / clearRunInFlight / isRunResumable', () => {
  it('marks an existing tab in-flight with the session', () => {
    const prior: ComposeRunPersistenceSnapshot = { version: 1, tabs: [tab({ instanceKey: 'upload:a' })] };
    const out = markRunInFlight(prior, 'upload:a', { inFlight: true, dispatchedAt: NOW }, 'sess-1');
    expect(out?.tabs[0].run).toEqual({ inFlight: true, dispatchedAt: NOW });
    expect(out?.tabs[0].sessionId).toBe('sess-1');
    expect(out?.tabs[0].savedAt).toBe(NOW);
  });

  it('mark is a no-op for an absent tab', () => {
    const prior: ComposeRunPersistenceSnapshot = { version: 1, tabs: [tab({ instanceKey: 'upload:a' })] };
    const out = markRunInFlight(prior, 'upload:missing', { inFlight: true, dispatchedAt: NOW });
    expect(out).toBe(prior);
  });

  it('clear flips inFlight false but keeps the tab + session', () => {
    const prior: ComposeRunPersistenceSnapshot = {
      version: 1,
      tabs: [tab({ instanceKey: 'upload:a', sessionId: 'sess-1', run: { inFlight: true, dispatchedAt: NOW } })],
    };
    const out = clearRunInFlight(prior, 'upload:a');
    expect(out?.tabs[0].run).toEqual({ inFlight: false, dispatchedAt: NOW });
    expect(out?.tabs[0].sessionId).toBe('sess-1');
  });

  it('isRunResumable: true only for an in-flight, young run', () => {
    expect(isRunResumable({ inFlight: true, dispatchedAt: NOW - 1000 }, NOW)).toBe(true);
    expect(isRunResumable({ inFlight: false, dispatchedAt: NOW - 1000 }, NOW)).toBe(false);
    expect(isRunResumable({ inFlight: true, dispatchedAt: NOW - COMPOSE_RUN_IN_FLIGHT_MAX_MS - 1 }, NOW)).toBe(false);
    expect(isRunResumable(undefined, NOW)).toBe(false);
  });

  // UAT round-6 (item #15a): the resumability window must cover a worst-case dispatch→durable-findings
  // span — retrieval (additive) + the 300s OpenAI per-attempt timeout + ledger/SSE tail + client poll
  // granularity + clock skew. 420s comfortably covers a ~2–3min Thorough run AND a near-timeout run.
  it('isRunResumable: the 420s window covers a ~3min run + a near-timeout run, but not a stale one', () => {
    expect(COMPOSE_RUN_IN_FLIGHT_MAX_MS).toBe(420_000);
    // A ~3min Thorough run (the owner's repro) that started 3min ago is still resumable.
    expect(isRunResumable({ inFlight: true, dispatchedAt: NOW - 180_000 }, NOW)).toBe(true);
    // A run that hit the ~300s ceiling and the user returns shortly after is still resumable.
    expect(isRunResumable({ inFlight: true, dispatchedAt: NOW - 310_000 }, NOW)).toBe(true);
    // Past the window, a run that produced nothing is treated as dead.
    expect(isRunResumable({ inFlight: true, dispatchedAt: NOW - 420_001 }, NOW)).toBe(false);
  });
});

// ---------------------------------------------------------------------------
// clearRunInFlightBySession (UAT round-6 item #15a — completion clear keyed by session)
// ---------------------------------------------------------------------------

describe('clearRunInFlightBySession', () => {
  it('clears the in-flight flag for the tab bound to the matching session', () => {
    const prior: ComposeRunPersistenceSnapshot = {
      version: 1,
      tabs: [
        tab({ instanceKey: 'upload:a', sessionId: 'sess-1', run: { inFlight: true, dispatchedAt: NOW } }),
        tab({ instanceKey: 'upload:b', sessionId: 'sess-2', run: { inFlight: true, dispatchedAt: NOW } }),
      ],
    };
    const out = clearRunInFlightBySession(prior, 'sess-1');
    expect(out?.tabs.find(t => t.instanceKey === 'upload:a')?.run?.inFlight).toBe(false);
    // The other session's tab is untouched.
    expect(out?.tabs.find(t => t.instanceKey === 'upload:b')?.run?.inFlight).toBe(true);
    // The tab + its session are preserved (only the flag flips).
    expect(out?.tabs.find(t => t.instanceKey === 'upload:a')?.sessionId).toBe('sess-1');
  });

  it('is a no-op when no in-flight tab matches the session (and when sessionId is falsy)', () => {
    const prior: ComposeRunPersistenceSnapshot = {
      version: 1,
      tabs: [tab({ instanceKey: 'upload:a', sessionId: 'sess-1', run: { inFlight: true, dispatchedAt: NOW } })],
    };
    expect(clearRunInFlightBySession(prior, 'sess-none')).toBe(prior);
    expect(clearRunInFlightBySession(prior, undefined)).toBe(prior);
    expect(clearRunInFlightBySession(null, 'sess-1')).toBeNull();
  });

  it('is a no-op when the matching tab is already not in-flight (idempotent)', () => {
    const prior: ComposeRunPersistenceSnapshot = {
      version: 1,
      tabs: [tab({ instanceKey: 'upload:a', sessionId: 'sess-1', run: { inFlight: false, dispatchedAt: NOW } })],
    };
    expect(clearRunInFlightBySession(prior, 'sess-1')).toBe(prior);
  });
});

// ---------------------------------------------------------------------------
// findings detection (the resume poll's signal)
// ---------------------------------------------------------------------------

describe('findLatestFindingsPayload / hasFindings', () => {
  const findingEntry = (turn: number, risk: string, n: number): ComposeLedgerOutputLike => ({
    key: `b1@t${turn}`,
    bindingId: 'b1',
    turn,
    disposition: 'compose',
    payload: {
      overallRisk: risk,
      flaggedSections: Array.from({ length: n }, (_, i) => ({ quotedText: `q${i}`, explanation: `e${i}` })),
    },
  });

  it('returns null for empty / non-findings ledgers', () => {
    expect(findLatestFindingsPayload(null)).toBeNull();
    expect(findLatestFindingsPayload([])).toBeNull();
    expect(hasFindings([])).toBe(false);
    expect(
      hasFindings([{ disposition: 'compose', turn: 1, payload: { html: '<p>draft</p>' } }])
    ).toBe(false);
  });

  it('detects a findings-shaped compose output', () => {
    expect(hasFindings([findingEntry(1, 'medium', 2)])).toBe(true);
    const payload = findLatestFindingsPayload([findingEntry(1, 'medium', 2)]);
    expect(payload?.overallRisk).toBe('medium');
    expect(payload?.flaggedSections).toHaveLength(2);
  });

  it('picks the LATEST turn (Thorough supersedes Quick)', () => {
    const payload = findLatestFindingsPayload([findingEntry(1, 'low', 1), findingEntry(2, 'high', 3)]);
    expect(payload?.overallRisk).toBe('high');
    expect(payload?.flaggedSections).toHaveLength(3);
  });

  it('treats a clean (zero-flag) review as present findings (length 0)', () => {
    const clean = findingEntry(1, 'low', 0);
    expect(hasFindings([clean])).toBe(true);
    expect(findLatestFindingsPayload([clean])?.flaggedSections).toHaveLength(0);
  });

  it('ignores non-compose dispositions', () => {
    expect(
      hasFindings([{ disposition: 'chat', turn: 1, payload: { overallRisk: 'x', flaggedSections: [{}] } }])
    ).toBe(false);
  });
});

// ---------------------------------------------------------------------------
// seed injection
// ---------------------------------------------------------------------------

describe('withComposeSessionId', () => {
  it('threads the session id into the compose seed', () => {
    const out = withComposeSessionId({ compose: { speDriveItemId: 'd1' } }, 'sess-9') as {
      compose: { composeSessionId?: string; speDriveItemId?: string };
    };
    expect(out.compose.composeSessionId).toBe('sess-9');
    expect(out.compose.speDriveItemId).toBe('d1');
  });

  it('returns the input unchanged when no session id', () => {
    const wd = { compose: { speDriveItemId: 'd1' } };
    expect(withComposeSessionId(wd, undefined)).toBe(wd);
  });

  it('returns the input unchanged when there is no compose object', () => {
    const wd = { notCompose: true };
    expect(withComposeSessionId(wd, 'sess-9')).toBe(wd);
  });

  it('does not mutate the input', () => {
    const wd = { compose: { speDriveItemId: 'd1' } };
    withComposeSessionId(wd, 'sess-9');
    expect((wd.compose as { composeSessionId?: string }).composeSessionId).toBeUndefined();
  });
});

// ---------------------------------------------------------------------------
// What an entry holds, and unsaved drafts
// ---------------------------------------------------------------------------

describe('unsaved drafts', () => {
  const draftTab = (savedAt: number) =>
    tab({
      instanceKey: draftTabKey('wstab-7-compose'),
      widgetData: { filename: 'Synthetic.docx', compose: { draft: { html: '<p>x</p>', fileName: 'Synthetic.docx' } } },
      savedAt,
    });
  const snapshot = (...tabs: PersistedComposeTab[]): ComposeRunPersistenceSnapshot => ({
    version: COMPOSE_RUN_STATE_SCHEMA_VERSION,
    tabs,
  });

  it('are stored under the id of their tab, without a file name, and outlive the time limit', () => {
    const store = makeStorage();
    writeComposeRunState(snapshot(draftTab(1)), store);
    const [entry] = readComposeRunState(NOW + COMPOSE_RUN_STATE_TTL_MS * 2, store)!.tabs;
    expect(tabIdOfDraftKey(entry.instanceKey)).toBe('wstab-7-compose');
    expect(draftHtmlOfEntry(entry)).toBe('<p>x</p>');
    expect(store.map.get(COMPOSE_RUN_STATE_STORAGE_KEY)).not.toContain('Synthetic');
  });

  it('stay, unopened, under a key without a person, and nothing else does', () => {
    const named = { ...draftTab(Date.now()), instanceKey: 'name:Draft response' };
    localStorage.setItem(COMPOSE_RUN_STATE_STORAGE_KEY, JSON.stringify(snapshot(named, tab({ savedAt: NOW }))));
    expect(readComposeRunState(NOW)).toBeNull();
    writeComposeRunState(snapshot(tab({ savedAt: NOW })));
    const left = JSON.parse(localStorage.getItem(COMPOSE_RUN_STATE_STORAGE_KEY)!) as ComposeRunPersistenceSnapshot;
    expect(left.tabs.map(draftHtmlOfEntry)).toEqual(['<p>x</p>']);
    expect(left.version).toBe(COMPOSE_RUN_STATE_SCHEMA_VERSION);

    for (const raw of [JSON.stringify(snapshot(tab({ savedAt: NOW }))), '{not json']) {
      localStorage.setItem(COMPOSE_RUN_STATE_STORAGE_KEY, raw);
      expect(readComposeRunState(NOW)).toBeNull();
      expect(localStorage.getItem(COMPOSE_RUN_STATE_STORAGE_KEY)).toBeNull();
    }
  });

  it('are removed from a key without a person 30 days after their date, or after they were first seen', () => {
    const DAY = 24 * 60 * 60 * 1000;
    const start = Date.UTC(2026, 0, 31);
    const now = jest.spyOn(Date, 'now').mockReturnValue(start);
    const left = (): string[] => {
      readComposeRunState(start);
      const raw = localStorage.getItem(COMPOSE_RUN_STATE_STORAGE_KEY);
      return raw ? (JSON.parse(raw) as ComposeRunPersistenceSnapshot).tabs.map(t => tabIdOfDraftKey(t.instanceKey)) : [];
    };
    const at = (id: string, savedAt: unknown) => ({ ...draftTab(0), instanceKey: draftTabKey(id), savedAt: savedAt as number });
    try {
      localStorage.setItem(
        COMPOSE_RUN_STATE_STORAGE_KEY,
        JSON.stringify(snapshot(at('old', start - 31 * DAY), at('recent', start - 29 * DAY), at('undated', undefined)))
      );
      expect(left()).toEqual(['recent', 'undated']);
      now.mockReturnValue(start + 2 * DAY);
      expect(left()).toEqual(['undated']);
      now.mockReturnValue(start + 31 * DAY);
      expect(left()).toEqual([]);
      expect(localStorage.getItem(COMPOSE_RUN_STATE_STORAGE_KEY)).toBeNull();
    } finally {
      now.mockRestore();
    }
  });

  it('leave the store only when the server holds the same text', () => {
    const stored = snapshot({ ...draftTab(NOW), sessionId: 's-1' }, tab({ savedAt: NOW }));
    const isHere = (): boolean => true;
    expect(removeStoredDrafts(stored, (_id, html) => html === '<p>y</p>', 's-1', isHere)?.tabs).toHaveLength(2);
    expect(
      removeStoredDrafts(stored, id => id === 'wstab-7-compose', 's-1', isHere)?.tabs.map(t => t.instanceKey)
    ).toEqual([tab().instanceKey]);
  });

  it('stay when the server holds the text for another session, or another window has the tab without one', () => {
    const isStored = (): boolean => true;
    const ofSession = snapshot({ ...draftTab(NOW), sessionId: 's-1' });
    expect(removeStoredDrafts(ofSession, isStored, 's-2', () => true)?.tabs).toHaveLength(1);
    const ofNone = snapshot(draftTab(NOW));
    expect(removeStoredDrafts(ofNone, isStored, 's-2', () => false)?.tabs).toHaveLength(1);
    expect(removeStoredDrafts(ofNone, isStored, 's-2', () => true)).toBeNull();
  });

  const ID = 'wstab-1700000000000000-compose';
  const SESSION = '11111111-1111-4111-8111-111111111111';
  const OTHER_SESSION = '22222222-2222-4222-8222-222222222222';
  const drafted = (sessionId?: string): PersistedComposeTab =>
    tab({
      instanceKey: draftTabKey(ID),
      widgetData: { compose: { draft: { ledgerRef: 'loop@t1', sessionId: SESSION } } },
      savedAt: NOW,
      sessionId,
    });

  it('of a tab with a drafted answer are named by its ids, for the session of the entry, and outlive the time limit', () => {
    const store = makeStorage();
    writeComposeRunState(snapshot(drafted(SESSION)), store);
    const read = readComposeRunState(NOW + COMPOSE_RUN_STATE_TTL_MS * 2, store);
    expect(draftTabsOf(read, SESSION)).toMatchObject([{ id: ID, widgetData: drafted().widgetData }]);
    expect(draftTabsOf(read, OTHER_SESSION)).toEqual([]);
  });

  it('belong to the session they were written for last, or to none', () => {
    const later = upsertPersistedComposeTab(snapshot({ ...draftTab(1), sessionId: SESSION }), draftTab(2));
    expect(later.tabs.map(entry => entry.sessionId)).toEqual([undefined]);
  });

  it('of an open tab lose their entry whatever session it names, when the id is that tab in every session', () => {
    const before = snapshot(drafted(SESSION), { ...draftTab(NOW), sessionId: SESSION });
    expect(removeDraftsOfTabs(before, OTHER_SESSION, [ID, 'wstab-7-compose'])?.tabs).toEqual([before.tabs[1]]);
  });

  it('go with a deleted session when they were started from an answer of it', () => {
    const before = snapshot(drafted(SESSION), { ...draftTab(NOW), sessionId: SESSION });
    const left = keepDraftsOfDeletedSession(before, SESSION, [], NOW).tabs;
    expect(left.map(entry => [entry.instanceKey, entry.sessionId])).toEqual([[draftTabKey('wstab-7-compose'), undefined]]);
  });

  it('stay in the session they are kept for when another one, with the answer of the tab, is deleted', () => {
    const before = snapshot(drafted(OTHER_SESSION), tab({ widgetData: drafted().widgetData, sessionId: OTHER_SESSION }));
    expect(keepDraftsOfDeletedSession(before, SESSION, [], NOW).tabs).toEqual([before.tabs[0]]);
  });

  it('are found in the tab with the id that the entry of a document or an answer keeps', () => {
    const store = makeStorage();
    writeComposeRunState(snapshot(tab({ savedAt: NOW, tabId: ID })), store);
    const again = upsertPersistedComposeTab(readComposeRunState(NOW, store), tab({ savedAt: NOW }));
    expect(again.tabs[0].tabId).toBe(ID);
  });
});

describe('changeComposeRunState', () => {
  const ID = 'wstab-1700000000000000-compose';
  const OWN = 'wstab-1700000000000001-compose';
  const answer = tab({ savedAt: NOW, tabId: ID, sessionId: 's-1', run: { inFlight: true, dispatchedAt: NOW } });
  const named = tab({ instanceKey: draftTabKey(ID), savedAt: NOW });
  const withText = { ...named, widgetData: { compose: { draft: { html: '<p>x</p>' } } } };
  /** What is stored after `change`, while the text of tab `ID` is elsewhere. */
  const after = (
    before: PersistedComposeTab[],
    change: (snapshot: ComposeRunPersistenceSnapshot | null) => ComposeRunPersistenceSnapshot | null,
    isElsewhere = true
  ): Array<[string, string | undefined, string | undefined]> => {
    const store = makeStorage();
    writeComposeRunState({ version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs: before }, store);
    changeComposeRunState(change, ({ id }) => isElsewhere && id === ID, NOW, store);
    return (readComposeRunState(NOW, store)?.tabs ?? []).map(t => [t.instanceKey, t.tabId, t.sessionId]);
  };

  it('keeps the newest tab entries, as many as the draft store has texts, and those of open tabs', () => {
    const store = makeStorage();
    const idOf = (age: number): string => `wstab-${1700000000000000 + age}-compose`;
    const entries = Array.from({ length: MAX_RETAINED_DRAFTS + 3 }, (_, age) => ({
      ...withText,
      instanceKey: draftTabKey(idOf(age)),
      savedAt: NOW - age,
    }));
    const document = tab({ savedAt: NOW - 1000 });
    const isOpenHere = (id: string): boolean => id === idOf(MAX_RETAINED_DRAFTS + 1);
    const next = { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs: [...entries, document] };
    changeComposeRunState(() => next, () => true, NOW, store, isOpenHere);
    const kept = [...entries.slice(0, MAX_RETAINED_DRAFTS), entries[MAX_RETAINED_DRAFTS + 1], document];
    expect(readComposeRunState(NOW, store)?.tabs.map(t => t.instanceKey)).toEqual(kept.map(t => t.instanceKey));
  });

  it('keeps the tab entry of a text that is elsewhere, and removes it otherwise', () => {
    expect(after([named, tab({ savedAt: NOW, tabId: OWN })], () => null)).toEqual([[draftTabKey(ID), undefined, undefined]]);
    expect(after([named], () => null, false)).toEqual([]);
  });

  it('gives the entry of an answer to another tab, and the text a tab entry in its own session', () => {
    const next = tab({ savedAt: NOW, tabId: OWN, sessionId: 's-2' });
    const toOwn = (prev: ComposeRunPersistenceSnapshot | null) => upsertPersistedComposeTab(prev, next);
    expect(after([answer], toOwn)).toEqual([
      [answer.instanceKey, OWN, 's-2'],
      [draftTabKey(ID), undefined, 's-1'],
    ]);
    expect(after([answer], toOwn, false)).toEqual([[answer.instanceKey, OWN, 's-2']]);
    expect(after([answer], () => null)).toEqual([[draftTabKey(ID), undefined, 's-1']]);
    // With a tab entry already there, or for a change that leaves the tab, nothing is added.
    expect(after([answer, named], toOwn)).toHaveLength(2);
    expect(after([answer], prev => clearRunInFlight(prev, answer.instanceKey))).toEqual([[answer.instanceKey, ID, 's-1']]);
  });

  it('leaves a text that is elsewhere in its session, and lets only another text of the tab replace it', () => {
    const store = makeStorage();
    const stored = { version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs: [withText] };
    writeComposeRunState(stored, store);
    const change = (entry: PersistedComposeTab): PersistedComposeTab => {
      changeComposeRunState(prev => upsertPersistedComposeTab(prev, { ...entry, sessionId: 's-2' }), () => true, NOW, store);
      return readComposeRunState(NOW, store)!.tabs[0];
    };
    expect(draftHtmlOfEntry(change(named))).toBe('<p>x</p>');
    const changed = change({ ...named, widgetData: { compose: { draft: { html: '<p>y</p>' } } } });
    expect([draftHtmlOfEntry(changed), changed.sessionId]).toEqual(['<p>y</p>', undefined]);
  });

  it('does not write when nothing changes', () => {
    const store = makeStorage();
    writeComposeRunState({ version: COMPOSE_RUN_STATE_SCHEMA_VERSION, tabs: [named] }, store);
    const set = jest.spyOn(store, 'setItem');
    changeComposeRunState(prev => prev, () => true, NOW, store);
    expect(set).not.toHaveBeenCalled();
  });
});
