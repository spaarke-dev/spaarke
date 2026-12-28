/** What the browser's own copy of the open tabs holds, and when the text of an unsaved draft leaves it. */

let mockPersonId: string | undefined;
jest.mock('@spaarke/ui-components/utils/xrmContext', () => ({ getCurrentUserId: () => mockPersonId }));
jest.mock('@spaarke/ui-components', () => jest.requireActual('@spaarke/ui-components/utils/personalStorage'));

// eslint-disable-next-line import/first
import { dropStoredDrafts, localTabsOf, readLocalTabCopy, removeLocalTab, writeLocalTabCopy } from '../localTabCopy';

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

  dropStoredDrafts(KEY, (id, html) => id === 'd' && html === '<p>another text</p>');
  expect(raw()).toContain('Synthetic draft');
  dropStoredDrafts(KEY, (id, html) => id === 'd' && html === HTML);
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
