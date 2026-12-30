/**
 * ComposeWorkspace.twoWindows.test.tsx — the same unsaved draft is open in two browser windows of one person. With the real
 * `ComposeEditor`. The other window is a second workspace of the same tab, or its writes to the draft store; both windows share the
 * browser's storage, and the event that the browser sends for a write is sent here by `tell`.
 */

import * as React from 'react';
import { act, fireEvent, render, screen, within, type RenderResult } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { PaneEventBusProvider } from '@spaarke/ai-widgets/events';
import type { Editor } from '@tiptap/react';
import { ComposeDraftTabContext } from '../context/composeDraftTab';
import { signInAs } from '../__tests__/helpers/signedInPerson';
import {
  MAX_RETAINED_DRAFTS,
  clearComposeDraft,
  composeDraftKey,
  getComposeDraft,
  saveComposeDraft,
} from './composeDraftStore';
import {
  BROWSED_FILE_SEED,
  clearActiveComposeLogicalId,
  composeSeedKey,
  draftsOfTab,
  persistActiveComposeLogicalId,
} from './composeIdentity';
import { ComposeWorkspace } from './ComposeWorkspace';
import { __resetComposeAiToolbarActionsForTests, registerComposeAiToolbarAction } from './ComposeAiToolbar';

const saved: string[] = [];
let canSave = false;
/** What the session ledger has for the document. */
let rows: object[] = [];
/** The answer to an AI request of the editor. */
let aiAnswer: Promise<object> = Promise.resolve({});
const mockFetch = jest.fn(async (url: string, init?: { body?: string }): Promise<Response> => {
  if (url.includes('/create-on-save')) {
    saved.push(init?.body ?? '');
    if (canSave) {
      const answer = {
        documentRecordId: 'doc-1',
        documentSpeId: 'item-1',
        driveId: 'drive-1',
        versionId: 'v1',
        eTag: 'e1',
      };
      return { ok: true, status: 200, json: async () => ({ ...answer, size: 1 }) } as unknown as Response;
    }
  }
  if (rows.length > 0 && url.includes('/compose-outputs')) {
    const body = url.endsWith('/supersede') ? { key: 'b1@t9' } : rows;
    return { ok: true, status: 200, json: async () => body } as unknown as Response;
  }
  const { ApiError } = jest.requireActual('@spaarke/auth');
  throw new ApiError(404, 'Synthetic', {});
});
jest.mock('@spaarke/auth', () => ({
  ApiError: jest.requireActual('@spaarke/auth').ApiError,
  buildBffApiUrl: jest.requireActual('@spaarke/auth').buildBffApiUrl,
  authenticatedFetch: (url: string, init?: { body?: string }) => mockFetch(url, init),
  useAuth: () => ({
    isAuthenticated: true,
    getAccessToken: async () => 'test-access-token',
    authenticatedFetch: (url: string, init?: { body?: string }) => mockFetch(url, init),
    tenantId: 'test-tenant',
    logout: jest.fn(),
  }),
}));

const ID = 'draft-1';
const TAB = 'tab-1';
const FIRST = '<p>First text.</p>';
const NEWER = '<p>Newer text from the other window.</p>';
const NOTICE = 'compose-tab-draft-notice';
const stored = (): string | undefined => getComposeDraft(ID)?.html;
const textsOfTab = (): string[] => draftsOfTab(TAB).map(({ html }) => html.replace(/<[^>]+>/g, ''));
const wait = (ms: number): Promise<void> =>
  act(async () => void (await new Promise(resolve => setTimeout(resolve, ms))));

interface Opened extends RenderResult {
  editor: Editor;
  text: () => string;
  /** Type `text` at the start of the page. */
  type: (text: string) => void;
}

const openTab = (): RenderResult =>
  render(
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider>
        <ComposeDraftTabContext.Provider value={TAB}>
          <ComposeWorkspace
            bffBaseUrl="https://bff.example.test"
            driveId=""
            tenantId="test-tenant"
            enqueueComposeAction={() => aiAnswer}
          />
        </ComposeDraftTabContext.Provider>
      </PaneEventBusProvider>
    </FluentProvider>
  );

async function open(): Promise<Opened> {
  const result = openTab();
  await within(result.container).findByRole('textbox');
  await wait(200);
  const { editor } = result.container.querySelector('.ProseMirror') as unknown as { editor: Editor };
  return {
    ...result,
    editor,
    text: () => editor.getText(),
    type: text => act(() => void editor.commands.insertContentAt(1, text)),
  };
}

/** Every window writes what was typed in it now, as it does on its tick. */
const writeAll = (): void => act(() => void window.dispatchEvent(new Event('beforeunload', { cancelable: true })));
const tell = (key: string | null = composeDraftKey(ID)): void =>
  act(() => void window.dispatchEvent(new StorageEvent('storage', { key })));
const come = (): void => act(() => void window.dispatchEvent(new Event('focus')));

/** Save the page as a new document. */
async function save({ editor }: Opened): Promise<void> {
  canSave = true;
  fireEvent.keyDown(editor.view.dom, { key: 's', code: 'KeyS', ctrlKey: true });
  const name = await screen.findByRole('dialog');
  fireEvent.change(within(name).getByTestId('compose-save-name-input'), { target: { value: 'Synthetic' } });
  fireEvent.click(within(name).getByRole('button', { name: 'Save', hidden: true }));
  await wait(100);
}

/** Ask for a change of the paragraph the cursor is in. */
async function openInstructionDialog({ editor }: Opened): Promise<void> {
  registerComposeAiToolbarAction({
    id: 'compose-rewrite-instruction',
    label: 'Describe a change',
    tooltip: 'Describe a change in your own words.',
    bindingId: 'test-binding-rewrite',
    placement: 'primary',
    materializesInEditor: true,
    surfaces: ['selection', 'review-note'],
    inputPrompt: 'Describe the change.',
  });
  act(() => void editor.commands.setTextSelection(3));
  fireEvent.keyDown(editor.view.dom, { key: ' ', code: 'Space', ctrlKey: true });
  await screen.findByTestId('compose-instruction-dialog');
}

beforeEach(() => {
  window.localStorage.clear();
  window.sessionStorage.clear();
  signInAs('person-1');
  saved.length = 0;
  canSave = false;
  rows = [];
  aiAnswer = Promise.resolve({});
  persistActiveComposeLogicalId(ID, TAB);
  saveComposeDraft(ID, FIRST);
});

describe('a window in which nobody typed', () => {
  it.each([
    ['comes to the front', come],
    ['is shown again', () => act(() => void document.dispatchEvent(new Event('visibilitychange')))],
    ['hears that the draft was changed', tell],
    ['hears that the storage was changed as a whole', () => tell(null)],
  ])('shows the newer text when it %s, and is saved with it when it is left', async (_name, hear) => {
    const page = await open();
    const offers: number[] = [];
    const observer = new MutationObserver(() => void offers.push(page.queryAllByTestId(NOTICE).length));
    observer.observe(page.container, { childList: true, subtree: true });
    saveComposeDraft(ID, NEWER);
    hear();
    await wait(50);
    observer.disconnect();
    expect(page.text()).toBe('Newer text from the other window.');
    expect(offers.length).toBeGreaterThan(0);
    expect(Math.max(...offers)).toBe(0);
    page.unmount();
    await wait(50);
    expect(saved).toHaveLength(1);
    expect(saved[0]).toContain('Newer text from the other window.');
    expect(saved[0]).not.toContain('First text.');
    expect(stored()).toBe(NEWER);
  });

  it('keeps the cursor in its place, and undo does not bring the former text back', async () => {
    const page = await open();
    page.type('Mine. ');
    writeAll();
    act(() => void page.editor.commands.setTextSelection(4));
    saveComposeDraft(ID, NEWER);
    come();
    expect(page.text()).toBe('Newer text from the other window.');
    expect(page.editor.state.selection.from).toBe(4);
    act(() => void page.editor.commands.undo());
    expect(page.text()).toBe('Newer text from the other window.');
    // The cursor stays in the text when that is shorter.
    act(() => void page.editor.commands.setTextSelection(20));
    saveComposeDraft(ID, '<p>Short</p>');
    come();
    expect(page.editor.state.selection.from).toBeLessThanOrEqual(6);
  });

  it('is not changed by what it writes itself', async () => {
    const page = await open();
    saveComposeDraft(ID, NEWER);
    come();
    page.type('Mine. ');
    writeAll();
    expect(stored()).toContain('Mine. Newer text');
    tell();
    come();
    expect(page.text()).toBe('Mine. Newer text from the other window.');
    act(() => void page.editor.commands.undo());
    expect(page.text()).toBe('Newer text from the other window.');
    expect(draftsOfTab(TAB)).toHaveLength(1);
  });

  it('keeps the text when the other window has removed the draft, and is saved with it when it is left', async () => {
    const page = await open();
    saveComposeDraft(ID, NEWER);
    come();
    clearComposeDraft(ID);
    tell();
    come();
    expect(page.text()).toBe('Newer text from the other window.');
    page.unmount();
    await wait(50);
    expect(saved).toHaveLength(1);
    expect(saved[0]).toContain('Newer text from the other window.');
  });

  describe('when the other window saved the text as a document', () => {
    const savedInOther = async (): Promise<Opened> => {
      const page = await open();
      const other = await open();
      other.type('Theirs. ');
      writeAll();
      come();
      expect(page.text()).toBe('Theirs. First text.');
      await save(other);
      other.unmount();
      await wait(50);
      expect(saved).toHaveLength(1);
      expect(stored()).toBeUndefined();
      tell();
      return page;
    };

    it('says so, and is not saved again when it is left', async () => {
      const page = await savedInOther();
      expect(page.getByTestId(NOTICE)).toHaveTextContent('This text was saved as "Synthetic.docx" in another window.');
      const leave = new Event('beforeunload', { cancelable: true });
      act(() => void window.dispatchEvent(leave));
      expect(leave.defaultPrevented).toBe(false);
      page.unmount();
      await wait(50);
      expect(saved).toHaveLength(1);
      expect(stored()).toBeUndefined();
      expect(textsOfTab()).toEqual([]);
    });

    it('keeps what is typed after that, and is saved with it when it is left', async () => {
      const page = await savedInOther();
      page.type('Mine. ');
      writeAll();
      expect(stored()).toContain('Mine. Theirs. First text.');
      expect(textsOfTab()).toEqual(['Mine. Theirs. First text.']);
      tell();
      expect(page.queryByTestId(NOTICE)).toBeNull();
      page.unmount();
      await wait(50);
      expect(saved).toHaveLength(2);
      expect(saved[1]).toContain('Mine. Theirs. First text.');
    });

    it('is saved with what was typed there when that was not written yet', async () => {
      const page = await savedInOther();
      page.type('Mine. ');
      page.unmount();
      await wait(50);
      expect(saved).toHaveLength(2);
      expect(saved[1]).toContain('Mine. ');
    });
  });

  it('is not changed while the storage cannot be read, and shows the newer text after that', async () => {
    const page = await open();
    saveComposeDraft(ID, NEWER);
    const blocked = jest.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new Error('blocked');
    });
    try {
      tell();
      come();
      expect(page.text()).toBe('First text.');
    } finally {
      blocked.mockRestore();
    }
    come();
    expect(page.text()).toBe('Newer text from the other window.');
  });
});

describe('a window in which the person is entering text', () => {
  it('is not changed while an input method composes, and shows the newer text when nothing came of it', async () => {
    const page = await open();
    fireEvent.compositionStart(page.editor.view.dom);
    expect(page.editor.view.composing).toBe(true);
    saveComposeDraft(ID, NEWER);
    tell();
    come();
    expect(page.text()).toBe('First text.');
    fireEvent.compositionEnd(page.editor.view.dom);
    await wait(100);
    come();
    expect(page.text()).toBe('Newer text from the other window.');
  });

  it('is not changed while the instruction dialog is open', async () => {
    const page = await open();
    await openInstructionDialog(page);
    saveComposeDraft(ID, NEWER);
    come();
    expect(page.text()).toBe('First text.');
    fireEvent.click(screen.getByTestId('compose-instruction-cancel'));
    await wait(50);
    __resetComposeAiToolbarActionsForTests();
    come();
    expect(page.text()).toBe('Newer text from the other window.');
  });
});

const row = (payload: object): object => ({ key: 'b1@t1', bindingId: 'b1', turn: 1, disposition: 'compose', payload });
const withQuestion = (payload: object) => async (): Promise<Opened> => {
  rows = [row({ new_text: 'Suggested text.', ...payload })];
  const page = await open();
  expect(await screen.findByRole('button', { name: /^skip/i, hidden: true })).toBeInTheDocument();
  return page;
};
const answerQuestion = async (): Promise<void> => {
  fireEvent.click(screen.getByRole('button', { name: /^skip/i, hidden: true }));
  await wait(50);
};
const withSuggestion = async (): Promise<Opened> => {
  rows = [row({ new_text: 'Suggested text.' })];
  const page = await open();
  expect(page.text()).toContain('Suggested text.');
  return page;
};
const withNote = async (): Promise<Opened> => {
  rows = [row({ flaggedSections: [{ quotedText: 'First', explanation: 'A note.' }] })];
  const page = await open();
  expect(page.editor.getHTML()).toContain('data-comment-id');
  return page;
};

const withComment = async (): Promise<Opened> => {
  const page = await open();
  act(() => void page.editor.commands.setTextSelection({ from: 1, to: 6 }));
  fireEvent.click(page.getByTestId('compose-format-add-comment'));
  fireEvent.change(page.getByTestId('compose-comment-new-input'), { target: { value: 'A comment.' } });
  fireEvent.click(page.getByTestId('compose-comment-new-post'));
  fireEvent.click(page.getByTestId('compose-format-add-comment'));
  writeAll();
  expect(stored()).toContain('data-comment-id');
  return page;
};

describe('a window in which nobody typed, and in which something holds a place in the text', () => {
  let answerAi: () => void;

  it.each<[string, () => Promise<Opened>, (page: Opened) => Promise<void>]>([
    [
      'a question about where a suggestion goes is open',
      withQuestion({ target_text: 'First text.' }),
      () => answerQuestion(),
    ],
    [
      'a question about a suggestion for a changed paragraph is open',
      () => {
        saveComposeDraft(ID, '<p data-paraId="0000000A">First text.</p>');
        return withQuestion({ target_para_id: '0000000A' })();
      },
      () => answerQuestion(),
    ],
    [
      'an AI request for a paragraph is under way',
      async () => {
        aiAnswer = new Promise(resolve => (answerAi = () => resolve({})));
        const page = await open();
        await openInstructionDialog(page);
        fireEvent.change(screen.getByTestId('compose-instruction-input'), { target: { value: 'Shorter' } });
        fireEvent.click(screen.getByTestId('compose-instruction-submit'));
        await wait(50);
        __resetComposeAiToolbarActionsForTests();
        return page;
      },
      async () => {
        answerAi();
        await wait(50);
      },
    ],
    [
      'the comments panel is open for a selection',
      async () => {
        const page = await open();
        act(() => void page.editor.commands.setTextSelection({ from: 1, to: 6 }));
        fireEvent.click(page.getByTestId('compose-format-add-comment'));
        expect(page.getByTestId('compose-comment-new-composer')).toBeInTheDocument();
        return page;
      },
      async page => void fireEvent.click(page.getByTestId('compose-format-add-comment')),
    ],
  ])('offers the newer text while %s, and shows it after that', async (_name, openPage, end) => {
    const page = await openPage();
    saveComposeDraft(ID, NEWER);
    tell();
    expect(page.text()).toBe('First text.');
    expect(page.getByTestId(NOTICE)).toHaveTextContent('Open it');
    await end(page);
    come();
    expect(page.text()).toBe('Newer text from the other window.');
    expect(page.queryByTestId(NOTICE)).toBeNull();
  });

  it.each([
    ['a suggestion', withSuggestion],
    ['a review note', withNote],
    ['a comment', withComment],
  ])('offers a newer text without the place of %s, and shows one that has it', async (_name, openPage) => {
    const page = await openPage();
    const shown = page.text();
    const withPlace = page.editor.getHTML().replace('text.', 'text, and more.');
    saveComposeDraft(ID, NEWER);
    come();
    expect(page.text()).toBe(shown);
    expect(page.getByTestId(NOTICE)).toHaveTextContent('Open it');
    saveComposeDraft(ID, withPlace);
    come();
    expect(page.text()).toBe(shown.replace('text.', 'text, and more.'));
    expect(page.queryByTestId(NOTICE)).toBeNull();
  });

  it('shows the newer text when the place of a review note is not in the text here either', async () => {
    const page = await withNote();
    act(() => void page.editor.chain().selectAll().unsetCommentAnchor().run());
    writeAll();
    expect(stored()).not.toContain('data-comment-id');
    saveComposeDraft(ID, NEWER);
    come();
    expect(page.text()).toBe('Newer text from the other window.');
    expect(page.queryByTestId(NOTICE)).toBeNull();
  });

  it('still offers the newer text when the person types over the one that is shown, and keeps both', async () => {
    const page = await withNote();
    saveComposeDraft(ID, NEWER);
    come();
    act(() => void page.editor.commands.insertContentAt(1, 'Typed here. '));
    come();
    expect(page.getByTestId(NOTICE)).toHaveTextContent('Open it');
    fireEvent.click(within(page.getByTestId(NOTICE)).getByRole('button', { name: 'Open it' }));
    await wait(200);
    expect(page.getByRole('textbox')).toHaveTextContent('Newer text from the other window.');
    expect(stored()).toBe(NEWER);
    expect(Object.values({ ...localStorage }).join()).toContain('Typed here. ');
  });

  it('offers a newer text with a suggestion that is not here', async () => {
    const page = await open();
    saveComposeDraft(
      ID,
      '<p>First <span data-compose-mark="insertion" data-binding="b1" data-ledger-ref="b1@t1">new </span>text.</p>'
    );
    come();
    expect(page.text()).toBe('First text.');
    expect(page.getByTestId(NOTICE)).toHaveTextContent('Open it');
  });

  it.each([
    ['comes to the front', come],
    ['is shown again', () => act(() => void document.dispatchEvent(new Event('visibilitychange')))],
    ['hears that the draft was changed', tell],
  ])('offers the newer text when it %s, and "Open it" shows it', async (_name, hear) => {
    const page = await withNote();
    saveComposeDraft(ID, NEWER);
    hear();
    fireEvent.click(within(page.getByTestId(NOTICE)).getByRole('button', { name: 'Open it' }));
    await wait(200);
    expect(page.getByRole('textbox')).toHaveTextContent('Newer text from the other window.');
    expect(page.queryByTestId(NOTICE)).toBeNull();
    expect(stored()).toBe(NEWER);
    expect(saved).toHaveLength(0);
  });

  it('leaves the newer text in place when it is closed, also after its tick', async () => {
    const page = await withNote();
    saveComposeDraft(ID, NEWER);
    come();
    writeAll();
    page.unmount();
    await wait(50);
    expect(saved).toHaveLength(0);
    expect(textsOfTab()).toEqual(['Newer text from the other window.']);
  });

  it('leaves the newer text in place when its own is saved, and offers it', async () => {
    const page = await withNote();
    saveComposeDraft(ID, NEWER);
    come();
    await save(page);
    expect(saved).toHaveLength(1);
    expect(saved[0]).toContain('First text.');
    expect(textsOfTab()).toEqual(['Newer text from the other window.']);
    expect(page.getByTestId(NOTICE)).toHaveTextContent('Open it');
  });
});

describe('two windows that both changed the text', () => {
  it('keep both texts, and each window goes on with its own and offers the other', async () => {
    const one = await open();
    const two = await open();
    one.type('One. ');
    two.type('Two. ');
    writeAll();
    expect(textsOfTab().sort()).toEqual(['One. First text.', 'Two. First text.']);
    tell();
    expect(one.text()).toBe('One. First text.');
    expect(two.text()).toBe('Two. First text.');
    for (const { container } of [one, two]) {
      expect(within(container).getAllByRole('button', { name: 'Open it' })).toHaveLength(1);
    }
    one.type('A');
    two.type('B');
    writeAll();
    expect(textsOfTab().sort()).toEqual(['AOne. First text.', 'BTwo. First text.']);
  });

  it.each([
    ['an answer of a chat', composeSeedKey({ draft: { ledgerRef: 'b1@t1', sessionId: 'session-1' } })],
    ['a file from the computer', BROWSED_FILE_SEED],
  ])('keep the source of a text typed in %s when its note is gone', async (_name, seed) => {
    rows = [{ key: 'b1@t1', payload: { body_html: '<p>Drafted.</p>' } }];
    persistActiveComposeLogicalId(ID, TAB, seed);
    const page = openTab();
    // The text of an answer is offered. The other one is shown.
    if (seed !== BROWSED_FILE_SEED) fireEvent.click(await page.findByRole('button', { name: 'Open it' }));
    await page.findByRole('textbox');
    await wait(200);
    const { editor } = page.container.querySelector('.ProseMirror') as unknown as { editor: Editor };
    expect(editor.getText()).toBe('First text.');
    clearActiveComposeLogicalId(ID, TAB);
    saveComposeDraft(ID, NEWER);
    act(() => void editor.commands.insertContentAt(1, 'Typed here. '));
    writeAll();
    expect(stored()).toBe(NEWER);
    expect(draftsOfTab(TAB).map(draft => [draft.html, draft.seed])).toEqual([['<p>Typed here. First text.</p>', seed]]);
    page.unmount();

    if (seed === BROWSED_FILE_SEED) return;
    rows = [{ key: 'b1@t1', payload: null, state: 'unavailable' }];
    const again = openTab();
    await wait(200);
    expect(mockFetch.mock.calls.at(-1)?.[0]).toContain('/compose-outputs');
    expect(again.queryByTestId(NOTICE)).toBeNull();
    expect(again.queryByRole('textbox')).toBeNull();
  });

  it('keep both when the browser has as many drafts as it keeps, all of them newer', async () => {
    const page = await open();
    page.type('Mine. ');
    saveComposeDraft(ID, NEWER);
    const later = new Date(Date.now() + 60_000).toISOString();
    for (let i = 0; i < MAX_RETAINED_DRAFTS; i += 1) {
      const id = `other-${i}`;
      window.localStorage.setItem(
        `${composeDraftKey(id)}__u:person-1`,
        JSON.stringify({ logicalId: id, html: '<p>x</p>', savedAt: later })
      );
    }
    writeAll();
    expect(textsOfTab().sort()).toEqual(['Mine. First text.', 'Newer text from the other window.']);
  });

  it('keep the stored text when there is no room for the other, which is written once there is', async () => {
    const page = await open();
    page.type('Mine. ');
    saveComposeDraft(ID, NEWER);
    const full = jest.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('full');
    });
    try {
      writeAll();
    } finally {
      full.mockRestore();
    }
    expect(textsOfTab()).toEqual(['Newer text from the other window.']);
    expect(page.text()).toBe('Mine. First text.');
    writeAll();
    expect(textsOfTab().sort()).toEqual(['Mine. First text.', 'Newer text from the other window.']);
  });

  it('and one was saved after it was written: the document stays as it is, and the later text of the other is offered', async () => {
    const page = await open();
    page.type('Mine. ');
    writeAll();
    await save(page);
    expect(textsOfTab()).toEqual([]);
    persistActiveComposeLogicalId(ID, TAB);
    saveComposeDraft(ID, NEWER);
    tell();
    come();
    expect(page.text()).toBe('Mine. First text.');
    expect(page.getByTestId('compose-tab-draft-notice')).toHaveTextContent('Open it');
  });

  it.each([
    ['before', () => undefined],
    ['after', writeAll],
  ])(
    'and one is saved %s it was written: the other text stays, and the document is not changed by it',
    async (_name, write) => {
      const page = await open();
      page.type('Mine. ');
      saveComposeDraft(ID, NEWER);
      write();
      await save(page);
      expect(saved).toHaveLength(1);
      expect(saved[0]).toContain('Mine. ');
      expect(textsOfTab()).toEqual(['Newer text from the other window.']);

      // It is a document now: the draft of the other window is another text.
      saveComposeDraft(ID, '<p>Newest</p>');
      tell();
      come();
      expect(page.text()).toBe('Mine. First text.');
      expect(page.getByTestId('compose-tab-draft-notice')).toHaveTextContent('Open it');
    }
  );
});
