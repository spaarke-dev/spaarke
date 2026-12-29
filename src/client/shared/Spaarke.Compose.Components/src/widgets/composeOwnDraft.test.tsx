/**
 * composeOwnDraft.test.tsx — which text of an editor goes to the draft store, with the real `ComposeEditor`: it can write HTML in
 * another way than it was given, without an edit.
 */

import * as React from 'react';
import { act, render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { PaneEventBusProvider } from '@spaarke/ai-widgets/events';
import type { Editor } from '@tiptap/react';
import { ComposeEditor, type ComposeEditorHandle } from './ComposeEditor';
import { clearComposeDraft, getComposeDraft, saveComposeDraft } from './composeDraftStore';
import { ComposeOwnDraft, type DraftEditor } from './composeOwnDraft';
import { signInAs } from '../__tests__/helpers/signedInPerson';

jest.mock('@spaarke/auth', () => ({
  useAuth: () => ({
    isAuthenticated: true,
    getAccessToken: async () => 'test-access-token',
    authenticatedFetch: jest.fn(),
    tenantId: 'test-tenant',
    logout: jest.fn(),
  }),
}));

const ID = 'draft-1';
const NEWER = '<p>Newer, from another window</p>';
/** The editor writes `b` as `strong`, and puts the bare text in a paragraph. */
const GIVEN = 'Bare <b>text</b><ul><li>Item</li></ul>';

const stored = (): string | undefined => getComposeDraft(ID)?.html;

beforeEach(() => {
  window.localStorage.clear();
  signInAs('person-1');
});

describe('a real editor', () => {
  const page = (html: string, ref: React.Ref<ComposeEditorHandle>): React.JSX.Element => (
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider>
        <ComposeEditor ref={ref} docxBytes={null} initialHtml={html} sessionId="session-1" />
      </PaneEventBusProvider>
    </FluentProvider>
  );
  const open = async (html = GIVEN) => {
    const ref = React.createRef<ComposeEditorHandle>();
    const { rerender } = render(page(html, ref));
    await screen.findByRole('textbox');
    await act(async () => void (await new Promise(resolve => setTimeout(resolve, 20))));
    const { editor } = document.querySelector('.ProseMirror') as unknown as { editor: Editor };
    const own = new ComposeOwnDraft(() => ref.current);
    return {
      editor,
      write: () => own.write(ID, ref.current!.getDraftHtml()!),
      load: (next: string) => act(async () => rerender(page(next, ref))),
      html: () => ref.current!.getDraftHtml()!,
    };
  };

  it('writes nothing over a newer draft while nobody typed, also when its HTML is not the HTML it was given', async () => {
    const { write, html } = await open();
    expect(html()).not.toBe(GIVEN);
    saveComposeDraft(ID, NEWER);
    expect(write()).toBe(true);
    expect(stored()).toBe(NEWER);
  });

  it('writes its text when the store has none, and then leaves a newer one', async () => {
    const { write, html } = await open();
    write();
    expect(stored()).toBe(html());
    saveComposeDraft(ID, NEWER);
    write();
    expect(stored()).toBe(NEWER);
    clearComposeDraft(ID);
    write();
    expect(stored()).toBe(html());
  });

  it('writes each edit over whatever is there, also one that only changes the format or goes back to an earlier text', async () => {
    const { editor, write, html } = await open();
    const loaded = html();
    saveComposeDraft(ID, NEWER);
    act(() => void editor.commands.insertContentAt(1, 'X'));
    write();
    expect(stored()).toContain('X');
    act(() => void editor.commands.deleteRange({ from: 1, to: 2 }));
    expect(html()).toBe(loaded);
    write();
    expect(stored()).toBe(loaded);
    act(() => void editor.chain().selectAll().toggleItalic().run());
    write();
    expect(stored()).toContain('<em>');
  });

  it('counts another text it is given as loaded, not as an edit', async () => {
    const { editor, write, load, html } = await open();
    act(() => void editor.commands.insertContentAt(1, 'X'));
    write();
    await load('<p>Another <b>text</b></p>');
    expect(html()).toContain('Another');
    saveComposeDraft(ID, NEWER);
    write();
    expect(stored()).toBe(NEWER);
  });
});

describe('an editor', () => {
  const editor = { html: '<p>a</p>', loaded: '<p>a</p>' };
  const own = (given: string | null = null): ComposeOwnDraft =>
    new ComposeOwnDraft(
      () => ({ getDraftHtml: () => editor.html, getLoadedHtml: () => editor.loaded }),
      () => given
    );
  beforeEach(() => void Object.assign(editor, { html: '<p>a</p>', loaded: '<p>a</p>' }));

  it('says that its text is replaced only when that is unchanged and the store has another one than it was given', () => {
    const given = '<p>a </p>';
    const draft = own(given);
    expect(draft.isReplaced(ID)).toBe(false);
    saveComposeDraft(ID, given);
    expect(draft.isReplaced(ID)).toBe(false);
    editor.html = '<p>a with a suggestion</p>';
    draft.setUnchanged(ID);
    expect(draft.isReplaced(ID)).toBe(false);
    saveComposeDraft(ID, NEWER);
    expect(draft.isReplaced(ID)).toBe(true);
    editor.html = '<p>b</p>';
    expect(draft.isReplaced(ID)).toBe(false);
  });

  it('that does not say what it loaded has every text written', () => {
    const silent: DraftEditor = { getDraftHtml: () => '<p>a</p>' };
    saveComposeDraft(ID, NEWER);
    expect(new ComposeOwnDraft(() => silent).write(ID, '<p>a</p>')).toBe(true);
    expect(stored()).toBe('<p>a</p>');
  });

  it('does not count text as written that the store did not take', () => {
    const draft = own();
    saveComposeDraft(ID, NEWER);
    editor.html = '<p>b</p>';
    const full = jest.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new Error('full');
    });
    expect(draft.write(ID, editor.html)).toBe(false);
    full.mockRestore();
    expect(stored()).toBe(NEWER);
    expect(draft.write(ID, editor.html)).toBe(true);
    expect(stored()).toBe('<p>b</p>');
  });

  it('has what was put in at the load left out, and an edit after that written', () => {
    const draft = own();
    saveComposeDraft(ID, NEWER);
    expect(draft.isUnchanged(ID)).toBe(true);
    editor.html = '<p>a with a suggestion</p>';
    expect(draft.isUnchanged(ID)).toBe(false);
    draft.setUnchanged(ID);
    draft.write(ID, editor.html);
    expect(stored()).toBe(NEWER);
    editor.html = '<p>a, typed on</p>';
    draft.write(ID, editor.html);
    expect(stored()).toBe('<p>a, typed on</p>');
  });

  it('keeps apart what it wrote of one draft and what it shows of another', () => {
    const draft = own();
    editor.html = '<p>b</p>';
    draft.write(ID, editor.html);
    saveComposeDraft('draft-2', NEWER);
    draft.write('draft-2', editor.html);
    expect(getComposeDraft('draft-2')?.html).toBe('<p>b</p>');
  });
});
