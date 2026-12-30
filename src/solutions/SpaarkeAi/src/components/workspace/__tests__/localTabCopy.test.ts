/** What the browser's own copy of the open tabs holds, and when the text of an unsaved draft leaves it. */

let mockPersonId: string | undefined;
jest.mock('@spaarke/ui-components/utils/xrmContext', () => ({ getCurrentUserId: () => mockPersonId }));
jest.mock('@spaarke/ui-components', () => jest.requireActual('@spaarke/ui-components/utils/personalStorage'));

// eslint-disable-next-line import/first
import { MAX_RETAINED_DRAFTS } from '@spaarke/compose-components/widgets/composeDraftStore';
// eslint-disable-next-line import/first
import { installWebLocks } from '../../../__tests__/helpers/webLocks';
// eslint-disable-next-line import/first
import { OpenTabClaims } from '../openTabClaims';
// eslint-disable-next-line import/first
import {
  dropStoredDrafts,
  keepDraftsOfDeletedSession,
  keepOwnTextOfLostSession,
  localTabsOf,
  pruneLocalTabCopy,
  readLocalTabCopy,
  removeLocalTab,
  writeLocalTabCopy,
} from '../localTabCopy';

const KEY = 'tabs-key';
const PERSON_KEY = 'tabs-key__u:person-1';
const DOCUMENT_ID = '11111111-1111-4111-8111-111111111111';
const HTML = '<p>Synthetic draft</p>';

const draft = (id: string, html = HTML) => ({
  id,
  widgetType: 'compose',
  widgetData: { filename: 'Synthetic.docx', compose: { draft: { html, fileName: 'Synthetic.docx' } } },
  displayName: 'Synthetic',
});
const viewer = {
  id: 'viewer',
  widgetType: 'document-viewer',
  widgetData: { filename: 'Synthetic.pdf', textContent: 'text', documentId: DOCUMENT_ID },
  displayName: 'Synthetic.pdf',
};

const never = (): boolean => false;
const raw = (): string => localStorage.getItem(PERSON_KEY) ?? '';

beforeEach(() => {
  localStorage.clear();
  mockPersonId = '{PERSON-1}';
});

it('holds ids and general titles, and the text of a draft the server has not confirmed', () => {
  writeLocalTabCopy(KEY, { tabs: [viewer, draft('d')], activeTabId: 'd' }, 'session-1', never);

  expect(JSON.parse(raw())).toEqual({
    tabs: [
      { id: 'viewer', widgetType: 'document-viewer', widgetData: { documentId: DOCUMENT_ID }, displayName: 'Document Viewer' },
      {
        id: 'd',
        widgetType: 'compose',
        widgetData: { compose: { draft: { html: HTML } } },
        displayName: 'Compose',
        sessionId: 'session-1',
      },
    ],
    activeTabId: 'd',
  });
});

it('reduces a copy that holds more when it reads it, and keeps its draft', () => {
  localStorage.setItem(PERSON_KEY, JSON.stringify({ tabs: [viewer, draft('d')], activeTabId: null }));

  expect(readLocalTabCopy(KEY)?.tabs.map((t) => t.displayName)).toEqual(['Document Viewer', 'Compose']);
  expect(raw()).not.toContain('Synthetic.pdf');
  expect(raw()).toContain('Synthetic draft');
});

it('keeps a draft whose tab is not open, until the server has confirmed its text', () => {
  writeLocalTabCopy(KEY, { tabs: [draft('d')], activeTabId: 'd' }, 'session-1', never);
  writeLocalTabCopy(KEY, { tabs: [], activeTabId: null }, 'session-2', never);
  expect(raw()).toContain('Synthetic draft');

  dropStoredDrafts(KEY, (id, html) => id === 'd' && html === '<p>another text</p>', 'session-1');
  expect(raw()).toContain('Synthetic draft');
  dropStoredDrafts(KEY, (id, html) => id === 'd' && html === HTML, 'session-2');
  expect(raw()).toContain('Synthetic draft');
  dropStoredDrafts(KEY, (id, html) => id === 'd' && html === HTML, 'session-1');
  expect(raw()).not.toContain('Synthetic draft');
});

it('removes a draft whose tab the person closed', () => {
  writeLocalTabCopy(KEY, { tabs: [draft('d'), draft('e')], activeTabId: 'd' }, null, never);
  removeLocalTab(KEY, 'd');
  expect(readLocalTabCopy(KEY)?.tabs.map((t) => t.id)).toEqual(['e']);
});

it('offers a draft only to the session it was opened in, or to any session when there was none', () => {
  writeLocalTabCopy(KEY, { tabs: [draft('d')], activeTabId: 'd' }, 'session-1', never);
  const copy = readLocalTabCopy(KEY);
  expect(localTabsOf(copy, 'session-1')).toHaveLength(1);
  expect(localTabsOf(copy, 'session-2')).toHaveLength(0);

  localStorage.clear();
  writeLocalTabCopy(KEY, { tabs: [draft('d')], activeTabId: 'd' }, null, never);
  expect(localTabsOf(readLocalTabCopy(KEY), 'session-2')).toHaveLength(1);
});

describe('a tab with a drafted answer in which the person typed', () => {
  const SESSION = '22222222-2222-4222-8222-222222222222';
  const drafted = {
    id: 'a',
    widgetType: 'compose',
    widgetData: { compose: { draft: { ledgerRef: 'loop@t1', sessionId: SESSION } } },
    displayName: 'Synthetic answer.docx',
    isTextHere: true as const,
  };

  it('is held with its ids, for its session, whatever the server holds, until the tab is written without text', () => {
    writeLocalTabCopy(KEY, { tabs: [drafted], activeTabId: 'a' }, SESSION, never);
    expect(raw()).not.toContain('Synthetic');
    expect(localTabsOf(readLocalTabCopy(KEY), SESSION)).toMatchObject([{ id: 'a', widgetData: drafted.widgetData }]);
    expect(localTabsOf(readLocalTabCopy(KEY), 'session-2')).toEqual([]);

    // It stays while another session has other tabs open, and what that session has stored says nothing about it.
    writeLocalTabCopy(KEY, { tabs: [viewer], activeTabId: 'viewer' }, 'session-2', () => true);
    dropStoredDrafts(KEY, () => true, 'session-2');
    expect(localTabsOf(readLocalTabCopy(KEY), SESSION).map((t) => t.id)).toContain('a');

    dropStoredDrafts(KEY, () => true, SESSION);
    expect(readLocalTabCopy(KEY)?.tabs.find((t) => t.id === 'a')?.isTextHere).toBe(true);

    const { isTextHere: _isTextHere, ...withoutText } = drafted;
    writeLocalTabCopy(KEY, { tabs: [withoutText], activeTabId: 'a' }, SESSION, never);
    expect(readLocalTabCopy(KEY)?.tabs.some((t) => t.isTextHere)).toBe(false);
  });

  it('is not held for any other session once its own was deleted', () => {
    writeLocalTabCopy(KEY, { tabs: [drafted], activeTabId: 'a' }, SESSION, never);
    keepDraftsOfDeletedSession(KEY, SESSION, []);
    expect(readLocalTabCopy(KEY)?.tabs).toEqual([]);
  });

  it('stays held for the session it is open in when that of the answer is deleted', () => {
    writeLocalTabCopy(KEY, { tabs: [drafted], activeTabId: 'a' }, 'session-2', never);
    keepDraftsOfDeletedSession(KEY, SESSION, []);
    expect(localTabsOf(readLocalTabCopy(KEY), 'session-2')).toMatchObject([{ id: 'a', isTextHere: true }]);
    expect(localTabsOf(readLocalTabCopy(KEY), 'session-3')).toEqual([]);
  });
});

describe('when a session was deleted', () => {
  it('holds the drafts of it for any session, and leaves those of other sessions to them', () => {
    writeLocalTabCopy(KEY, { tabs: [draft('kept-before')], activeTabId: null }, 'gone', never);
    writeLocalTabCopy(KEY, { tabs: [draft('other'), viewer], activeTabId: 'viewer' }, 'session-2', never);

    expect(keepDraftsOfDeletedSession(KEY, 'gone', [draft('d', '<p>Second</p>')])).toBe(true);
    const copy = readLocalTabCopy(KEY)!;
    expect(copy.activeTabId).toBe('viewer');
    expect(localTabsOf(copy, 'session-3').map((t) => t.id).sort()).toEqual(['d', 'kept-before', 'viewer']);
    expect(localTabsOf(copy, 'session-2').map((t) => t.id)).toContain('other');
    expect(raw()).toContain('<p>Second</p>');
  });

  it('takes the place of the same tab without its text', () => {
    writeLocalTabCopy(KEY, { tabs: [draft('d')], activeTabId: 'd' }, 'gone', () => true);
    expect(raw()).not.toContain('Synthetic draft');
    expect(keepDraftsOfDeletedSession(KEY, 'gone', [draft('d')])).toBe(true);
    expect(readLocalTabCopy(KEY)?.tabs).toHaveLength(1);
    expect(raw()).toContain('Synthetic draft');
  });

  it('says that the text is not kept when the storage is full or the person is not known', () => {
    const full = jest.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('full');
    });
    try {
      expect(keepDraftsOfDeletedSession(KEY, 'gone', [draft('d')])).toBe(false);
    } finally {
      full.mockRestore();
    }
    mockPersonId = undefined;
    expect(keepDraftsOfDeletedSession(KEY, 'gone', [draft('d')])).toBe(false);
    expect(localStorage).toHaveLength(0);
  });
});

it('is kept per person, and not at all while the person is not known', () => {
  writeLocalTabCopy(KEY, { tabs: [draft('d')], activeTabId: 'd' }, null, never);
  mockPersonId = 'person-2';
  expect(readLocalTabCopy(KEY)).toBeNull();
  writeLocalTabCopy(KEY, { tabs: [viewer], activeTabId: null }, null, never);

  mockPersonId = 'person-1';
  expect(readLocalTabCopy(KEY)?.tabs.map((t) => t.id)).toEqual(['d']);

  mockPersonId = undefined;
  expect(readLocalTabCopy(KEY)).toBeNull();
  writeLocalTabCopy(KEY, { tabs: [draft('e')], activeTabId: 'e' }, null, never);
  expect(Object.keys(localStorage).sort()).toEqual([PERSON_KEY, `${KEY}__u:person-2`]);
});

it('does not open a copy that names no person, and leaves only its drafts there', () => {
  localStorage.setItem(KEY, JSON.stringify({ tabs: [viewer, draft('d')], activeTabId: 'd' }));
  expect(readLocalTabCopy(KEY)).toBeNull();
  const left = JSON.parse(localStorage.getItem(KEY)!);
  expect(left.tabs.map((t: { id: string }) => t.id)).toEqual(['d']);

  localStorage.setItem(KEY, JSON.stringify({ tabs: [viewer], activeTabId: null }));
  readLocalTabCopy(KEY);
  expect(localStorage.getItem(KEY)).toBeNull();
});

it('removes the drafts of a copy that names no person 30 days after it was first seen', () => {
  const DAY = 24 * 60 * 60 * 1000;
  const start = Date.UTC(2026, 0, 1);
  const now = jest.spyOn(Date, 'now').mockReturnValue(start);
  try {
    localStorage.setItem(KEY, JSON.stringify({ tabs: [draft('d')], activeTabId: 'd' }));
    readLocalTabCopy(KEY);
    now.mockReturnValue(start + 30 * DAY);
    expect(readLocalTabCopy(KEY)).toBeNull();
    expect(localStorage.getItem(KEY)).toContain('Synthetic draft');

    writeLocalTabCopy(KEY, { tabs: [draft('mine')], activeTabId: null }, null, never);
    now.mockReturnValue(start + 30 * DAY + 1);
    expect(readLocalTabCopy(KEY)?.tabs.map((t) => t.id)).toEqual(['mine']);
    expect(localStorage.getItem(KEY)).toBeNull();
    now.mockReturnValue(start + 300 * DAY);
    expect(readLocalTabCopy(KEY)?.tabs.map((t) => t.id)).toEqual(['mine']);
  } finally {
    now.mockRestore();
  }
});

describe('a text that is elsewhere', () => {
  const SESSION = '22222222-2222-4222-8222-222222222222';
  const elsewhere = ({ id }: { id: string }): boolean => id === 'a';
  const answer = {
    id: 'a',
    widgetType: 'compose',
    widgetData: { compose: { draft: { ledgerRef: 'loop@t1', sessionId: SESSION } } },
    displayName: 'Compose',
  };
  const kept = () => readLocalTabCopy(KEY)?.tabs.filter((t) => t.id === 'a').map((t) => [t.sessionId, t.isTextHere]);

  it('stays marked when another window writes its tabs, with or without that tab, or closes it', () => {
    writeLocalTabCopy(KEY, { tabs: [{ ...answer, isTextHere: true } as typeof answer], activeTabId: 'a' }, null, never);
    writeLocalTabCopy(KEY, { tabs: [answer, viewer], activeTabId: 'a' }, SESSION, never, elsewhere);
    expect(kept()).toEqual([[undefined, true]]);
    removeLocalTab(KEY, 'a', elsewhere);
    expect(kept()).toEqual([[undefined, true]]);
    removeLocalTab(KEY, 'a');
    expect(kept()).toEqual([]);
  });

  it('is marked, for its session, when another window leaves out the tab the server has', () => {
    writeLocalTabCopy(KEY, { tabs: [answer], activeTabId: 'a' }, SESSION, () => true);
    expect(kept()).toEqual([[SESSION, undefined]]);
    writeLocalTabCopy(KEY, { tabs: [viewer], activeTabId: null }, 'session-2', never, elsewhere);
    expect(kept()).toEqual([[SESSION, true]]);
  });

  it('is not replaced by the tab without it', () => {
    writeLocalTabCopy(KEY, { tabs: [draft('a')], activeTabId: 'a' }, null, never);
    writeLocalTabCopy(KEY, { tabs: [answer], activeTabId: 'a' }, SESSION, never, elsewhere);
    expect(raw()).toContain('Synthetic draft');
    writeLocalTabCopy(KEY, { tabs: [draft('a', '<p>Second</p>')], activeTabId: 'a' }, SESSION, never, elsewhere);
    expect(raw()).toContain('<p>Second</p>');
    expect(kept()).toEqual([[undefined, undefined]]);
    writeLocalTabCopy(KEY, { tabs: [viewer], activeTabId: null }, SESSION, () => true);
    expect(kept()).toHaveLength(1);
    keepDraftsOfDeletedSession(KEY, SESSION, [], elsewhere);
    expect(kept()).toHaveLength(1);
  });
});

describe('the number of tabs with text', () => {
  let locks: ReturnType<typeof installWebLocks>;
  beforeEach(() => void (locks = installWebLocks()));
  afterEach(() => locks.restore());

  const idOf = (n: number): string => `wstab-${1_700_000_000_000_000 + n}-compose`;
  const idsIn = (): string[] => readLocalTabCopy(KEY)!.tabs.map((t) => t.id);
  /** Each tab is open once, so that a higher number is a newer tab. */
  const writeTabs = (count: number): void => {
    for (let n = 0; n < count; n += 1) {
      writeLocalTabCopy(KEY, { tabs: [draft(idOf(n))], activeTabId: null }, null, never);
    }
  };

  it('is that of the newest ones, and those open here or in another window', async () => {
    writeTabs(MAX_RETAINED_DRAFTS + 3);
    const other = new OpenTabClaims();
    other.hold([idOf(1)]);
    const claims = new OpenTabClaims();
    const isOpenHere = (id: string): boolean => id === idOf(0);

    await pruneLocalTabCopy(KEY, claims, isOpenHere, ({ id }) => !claims.has(id));

    const newest = Array.from({ length: MAX_RETAINED_DRAFTS }, (_, age) => idOf(MAX_RETAINED_DRAFTS + 2 - age));
    expect(idsIn()).toEqual([...newest, idOf(1), idOf(0)]);
    // The claims taken to write the copy have ended: only the other window still has its tab.
    await Promise.resolve();
    expect(locks.heldNames()).toEqual([`spaarke-open-tab:${idOf(1)}`]);
    other.releaseAll();
  });

  it('counts a kept tab of a deleted session where it was, and one that is new to the copy as the newest', () => {
    writeLocalTabCopy(KEY, { tabs: [draft('first')], activeTabId: null }, 'gone', never);
    writeLocalTabCopy(KEY, { tabs: [draft('second')], activeTabId: null }, 'gone', never);

    expect(keepDraftsOfDeletedSession(KEY, 'gone', [draft('first'), draft('new')])).toBe(true);

    expect(idsIn()).toEqual(['new', 'second', 'first']);
  });
});

describe('when a session is no longer returned', () => {
  const LOST = '22222222-2222-4222-8222-222222222222';
  const ofUpload = {
    id: 'u',
    widgetType: 'compose',
    widgetData: { compose: { upload: { sessionId: LOST, sessionFileId: DOCUMENT_ID } } },
    displayName: 'Compose',
    isTextHere: true as const,
  };

  it('keeps only the text of the person, and the tabs with text of other sessions', () => {
    writeLocalTabCopy(KEY, { tabs: [draft('other')], activeTabId: null }, 'session-2', never);
    writeLocalTabCopy(KEY, { tabs: [draft('mine'), ofUpload, viewer], activeTabId: 'viewer' }, LOST, never);

    keepOwnTextOfLostSession(KEY, LOST, false);

    expect(readLocalTabCopy(KEY)?.tabs.map((t) => t.id)).toEqual(['mine', 'other']);
    expect(localTabsOf(readLocalTabCopy(KEY), 'session-2').map((t) => t.id)).toEqual(['other']);
  });

  it('takes the text of a blank page from the caller, for a page of the session or of none', () => {
    const blank = (id: string) => ({ id, widgetType: 'compose', widgetData: null, displayName: 'Compose' });
    writeLocalTabCopy(KEY, { tabs: [draft('confirmed')], activeTabId: null }, LOST, never);
    dropStoredDrafts(KEY, () => true, LOST);
    expect(raw()).not.toContain('Synthetic draft');
    // A page of a session is opened in that one only.
    expect(localTabsOf(readLocalTabCopy(KEY), 'session-2')).toEqual([]);
    expect(localTabsOf(readLocalTabCopy(KEY), LOST)).toHaveLength(1);

    const { tabs } = readLocalTabCopy(KEY)!;
    const others = [blank('none'), blank('empty'), { ...blank('other'), sessionId: 'session-2' }];
    localStorage.setItem(PERSON_KEY, JSON.stringify({ tabs: [...tabs, ...others], activeTabId: null }));
    keepOwnTextOfLostSession(KEY, LOST, true, undefined, ({ id }) => (id === 'empty' ? null : HTML));

    expect(readLocalTabCopy(KEY)?.tabs.map((t) => [t.id, t.widgetData !== null])).toEqual([
      ['confirmed', true],
      ['none', true],
      ['other', false],
    ]);
  });

  it('leaves a copy that has no tab of it, unless its surface had the session open', () => {
    writeLocalTabCopy(KEY, { tabs: [viewer], activeTabId: null }, 'session-2', never);
    keepOwnTextOfLostSession(KEY, LOST, false);
    expect(readLocalTabCopy(KEY)?.tabs).toHaveLength(1);
    keepOwnTextOfLostSession(KEY, LOST, true);
    expect(readLocalTabCopy(KEY)?.tabs).toHaveLength(0);
  });
});
