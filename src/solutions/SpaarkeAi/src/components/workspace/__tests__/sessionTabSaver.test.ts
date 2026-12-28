/** The rules `SessionTabSaver` owns: when the open tabs are saved, which ids go with a save, and what follows a failed one. */

import { httpError } from '../../../__tests__/helpers/httpError';
import { SessionTabSaver, isTemporaryFault, type TabSaveBody, type TabSaveProblem } from '../sessionTabSaver';
import type { WorkspaceTabPersistenceSnapshot } from '../WorkspaceTabManager';

const SESSION = 'session-1';

const tabs = (...ids: string[]): WorkspaceTabPersistenceSnapshot => ({
  tabs: ids.map((id) => ({ id, widgetType: 'worklist', widgetData: {}, displayName: 'Worklist' })),
  activeTabId: ids[0] ?? null,
});

const draftTab = (id: string, html: string): WorkspaceTabPersistenceSnapshot => ({
  tabs: [{ id, widgetType: 'compose', widgetData: { compose: { draft: { html } } }, displayName: 'Compose' }],
  activeTabId: id,
});

let sent: Array<{ sessionId: string; body: TabSaveBody }>;
let answers: Array<unknown>;
let problems: Array<TabSaveProblem | null>;
let failures: number;
let saver: SessionTabSaver;

/** Runs the timers up to `ms` and the promises they start. */
const pass = (ms = 200): Promise<void> => jest.advanceTimersByTimeAsync(ms);

beforeEach(() => {
  jest.useFakeTimers();
  sent = [];
  answers = [];
  problems = [];
  failures = 0;
  saver = new SessionTabSaver({
    isSameTab: (open, stored) => JSON.stringify(open.widgetData) === JSON.stringify(stored.widgetData),
    send: async (sessionId, body) => {
      sent.push({ sessionId, body });
      const answer = answers.shift();
      if (answer instanceof Promise) await answer;
      else if (answer !== undefined) throw answer;
    },
    onProblem: (_sessionId, problem) => problems.push(problem),
    onFailure: () => (failures += 1),
  });
});

afterEach(() => {
  saver.stop();
  jest.useRealTimers();
});

describe('stored tabs that are out of view', () => {
  const visible = draftTab('v', '<p>visible</p>');
  const unseen = draftTab('u', '<p>unseen</p>');
  const lastSent = (): string[] => sent[sent.length - 1].body.tabs.map((t) => t.id);

  it('go with every save unchanged, are never named, and stay when the visible tab is closed', async () => {
    saver.received(SESSION, unseen, visible);
    saver.save(SESSION, visible);
    await pass();
    expect(sent[0].body.tabs).toEqual([...visible.tabs, ...unseen.tabs]);

    saver.tabClosed(SESSION, 'v');
    saver.save(SESSION, tabs());
    await pass();
    expect(sent[1].body).toEqual({ tabs: unseen.tabs, activeTabId: null, closedTabIds: ['v'] });
  });

  it('are the open tab from the moment the same thing is open, also after it is closed', async () => {
    saver.received(SESSION, unseen, tabs());
    saver.save(SESSION, draftTab('v', '<p>unseen</p>'));
    await pass();
    expect(lastSent()).toEqual(['v']);
    saver.save(SESSION, tabs());
    await pass();
    expect(lastSent()).toEqual([]);
  });

  it('get another id when an open tab has theirs', async () => {
    saver.received(SESSION, draftTab('v', '<p>unseen</p>'), visible);
    saver.save(SESSION, visible);
    await pass();
    expect(new Set(lastSent()).size).toBe(2);
    expect(sent[0].body.tabs.map((t) => t.widgetData)).toEqual([
      visible.tabs[0].widgetData,
      { compose: { draft: { html: '<p>unseen</p>' } } },
    ]);
  });

  it('are left to the server when it returned them without content', async () => {
    saver.received(SESSION, { tabs: [{ ...unseen.tabs[0], state: 'unavailable' }], activeTabId: null }, visible);
    saver.save(SESSION, visible);
    await pass();
    expect(lastSent()).toEqual(['v']);
  });
});

describe('when tabs are saved', () => {
  it('sends nothing for a session whose stored tabs this browser does not have', async () => {
    saver.save(SESSION, tabs('a'));
    await pass(120_000);
    expect(sent).toHaveLength(0);

    saver.received(SESSION, null);
    saver.save(SESSION, tabs('a'));
    await pass();
    expect(sent).toHaveLength(1);
  });

  it('stops saving a session whose stored tabs are loaded again', async () => {
    saver.received(SESSION, null);
    saver.save(SESSION, tabs('a'));
    saver.expect(SESSION);
    saver.save(SESSION, tabs('b'));
    await pass(120_000);
    expect(sent).toHaveLength(0);
  });

  it('sends one save for several changes, with the last list', async () => {
    saver.received(SESSION, null);
    saver.save(SESSION, tabs('a'));
    saver.save(SESSION, tabs('a', 'b'));
    await pass();
    expect(sent.map((s) => s.body)).toEqual([tabs('a', 'b')]);
  });

  it('sends a newer list only after the save under way has ended', async () => {
    let finish!: () => void;
    answers.push(new Promise<void>((resolve) => (finish = resolve)));
    saver.received(SESSION, null);
    saver.save(SESSION, tabs('a'));
    await pass();
    saver.save(SESSION, tabs('b'));
    await pass(5_000);
    expect(sent).toHaveLength(1);

    finish();
    await pass();
    expect(sent.map((s) => s.body.activeTabId)).toEqual(['a', 'b']);
  });

  it('sends a waiting save at once when the person goes to another session', async () => {
    saver.received(SESSION, null);
    saver.save(SESSION, tabs('a'));
    saver.flush(SESSION);
    await pass(0);
    expect(sent.map((s) => s.sessionId)).toEqual([SESSION]);
  });
});

describe('ids of closed tabs and discarded drafts', () => {
  it('go with every save until one that carried them has succeeded', async () => {
    saver.received(SESSION, null);
    answers.push(httpError(503), httpError(413));
    saver.tabClosed(SESSION, 'closed');
    saver.draftDiscarded(SESSION, 'discarded');
    saver.save(SESSION, tabs('a'));
    await pass();
    saver.save(SESSION, tabs('a'));
    await pass();
    saver.save(SESSION, tabs('a'));
    await pass();
    saver.save(SESSION, tabs('a'));
    await pass();

    expect(sent.map((s) => [s.body.closedTabIds, s.body.discardedDraftTabIds])).toEqual([
      [['closed'], ['discarded']],
      [['closed'], ['discarded']],
      [['closed'], ['discarded']],
      [undefined, undefined],
    ]);
  });

  it('keeps an id that was added while a save was under way', async () => {
    let finish!: () => void;
    answers.push(new Promise<void>((resolve) => (finish = resolve)));
    saver.received(SESSION, null);
    saver.save(SESSION, tabs('a', 'b'));
    await pass();
    saver.tabClosed(SESSION, 'b');
    finish();
    await pass(0);
    expect(saver.hasUnsentIds(SESSION)).toBe(true);
    saver.save(SESSION, tabs('a'));
    await pass();
    expect(sent[1].body.closedTabIds).toEqual(['b']);
  });

  it('keeps an id of a tab that was closed before the stored tabs were received', async () => {
    saver.tabClosed(SESSION, 'closed');
    saver.expect(SESSION);
    saver.received(SESSION, null);
    saver.save(SESSION, tabs());
    await pass();
    expect(sent[0].body.closedTabIds).toEqual(['closed']);
  });
});

describe('a failed save', () => {
  beforeEach(() => saver.received(SESSION, null));

  it.each([
    ['a store fault', () => httpError(503, { title: 'x', errorCode: 'session.store-unavailable' })],
    ['no answer', () => new TypeError('Failed to fetch')],
  ])('is sent again after %s', async (_name, fault) => {
    answers.push(fault());
    saver.save(SESSION, tabs('a'));
    await pass();
    expect(sent).toHaveLength(1);
    await pass(2_000);
    expect(sent.map((s) => s.body)).toEqual([tabs('a'), tabs('a')]);
    expect(failures).toBe(1);
  });

  it.each([
    ['session.tab-draft-too-large', 413, 'draft-too-large'],
    ['session.tabs-too-large', 413, 'tabs-too-large'],
    ['session.too-many-tabs', 400, 'too-many-tabs'],
  ])('reports %s until a save succeeds, and is not sent again by itself', async (errorCode, status, problem) => {
    answers.push(httpError(status, { title: 'x', errorCode }));
    saver.save(SESSION, tabs('a'));
    await pass(300_000);
    expect(sent).toHaveLength(1);
    expect(problems).toEqual([problem]);

    saver.save(SESSION, tabs('a'));
    await pass();
    expect(problems).toEqual([problem, null]);
  });

  it('is neither reported nor sent again when the server does not know the session', async () => {
    answers.push(httpError(404));
    saver.save(SESSION, tabs('a'));
    await pass(300_000);
    expect(sent).toHaveLength(1);
    expect(failures).toBe(0);
  });
});

describe('whether the server holds a draft', () => {
  it('is known from a save that succeeded and from the stored tabs, and only for the same text', async () => {
    saver.received(SESSION, draftTab('returned', '<p>1</p>'));
    expect(saver.isDraftStored(SESSION, 'returned', '<p>1</p>')).toBe(true);

    answers.push(httpError(413));
    saver.save(SESSION, draftTab('new', '<p>2</p>'));
    await pass();
    expect(saver.isDraftStored(SESSION, 'new', '<p>2</p>')).toBe(false);
    saver.save(SESSION, draftTab('new', '<p>2</p>'));
    await pass();
    expect(saver.isDraftStored(SESSION, 'new', '<p>2</p>')).toBe(true);
    expect(saver.isDraftStored(SESSION, 'new', '<p>3</p>')).toBe(false);
    expect(saver.isDraftStored('session-2', 'new', '<p>2</p>')).toBe(false);
  });
});

it('takes a refusal for a lasting fault and a server or network fault for a passing one', () => {
  expect([httpError(503), httpError(429), new TypeError('x')].map(isTemporaryFault)).toEqual([true, true, true]);
  expect([httpError(403), httpError(400)].map(isTemporaryFault)).toEqual([false, false]);
});
