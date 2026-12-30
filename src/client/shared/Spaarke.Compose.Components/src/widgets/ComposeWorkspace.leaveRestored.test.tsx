/**
 * ComposeWorkspace.leaveRestored.test.tsx — a tab that opened with its unsaved draft is left without an edit: the text is saved as a
 * document, unless another window has written a newer one. With the real `ComposeEditor`, which writes some HTML in its own way.
 */

import * as React from 'react';
import { act, render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { PaneEventBusProvider } from '@spaarke/ai-widgets/events';
import type { Editor } from '@tiptap/react';
import { ComposeDraftTabContext } from '../context/composeDraftTab';
import { signInAs } from '../__tests__/helpers/signedInPerson';
import { getComposeDraft, saveComposeDraft } from './composeDraftStore';
import { draftsOfTab, persistActiveComposeLogicalId } from './composeIdentity';
import { ComposeWorkspace } from './ComposeWorkspace';

const urls: string[] = [];
let rows: object[] = [];
const mockFetch = jest.fn(async (url: string): Promise<Response> => {
  urls.push(url);
  if (url.includes('/compose-outputs') && rows.length > 0) {
    return { ok: true, status: 200, json: async () => rows } as unknown as Response;
  }
  const { ApiError } = jest.requireActual('@spaarke/auth');
  throw new ApiError(404, 'Synthetic', {});
});
jest.mock('@spaarke/auth', () => ({
  ApiError: jest.requireActual('@spaarke/auth').ApiError,
  authenticatedFetch: (url: string) => mockFetch(url),
  useAuth: () => ({
    isAuthenticated: true,
    getAccessToken: async () => 'test-access-token',
    authenticatedFetch: (url: string) => mockFetch(url),
    tenantId: 'test-tenant',
    logout: jest.fn(),
  }),
}));

const ID = 'draft-1';
const TAB = 'tab-1';
const NEWER = '<p>Newer,  from another window </p>';
const TYPED = '<p>Typed by the person.</p>';
const LEDGER = { ledgerRef: 'b1@t1', sessionId: 'chat-1' };
const saves = (): number => urls.filter(url => url.includes('create-on-save')).length;
const stored = (): string | undefined => getComposeDraft(ID)?.html;
const wait = (ms: number): Promise<void> =>
  act(async () => void (await new Promise(resolve => setTimeout(resolve, ms))));

beforeEach(() => {
  window.localStorage.clear();
  window.sessionStorage.clear();
  signInAs('person-1');
  urls.length = 0;
  rows = [];
});

/** Open the tab with its draft `html`, stored before. */
async function open(html: string, draftRef?: typeof LEDGER): Promise<{ editor: Editor; leave: () => Promise<void> }> {
  persistActiveComposeLogicalId(ID, TAB, draftRef ? `ledger:${draftRef.sessionId}:${draftRef.ledgerRef}` : '');
  saveComposeDraft(ID, html);
  const { unmount } = render(
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider>
        <ComposeDraftTabContext.Provider value={TAB}>
          <ComposeWorkspace
            bffBaseUrl="https://bff.example.test"
            driveId=""
            tenantId="test-tenant"
            {...(draftRef ? { initialDraftRef: draftRef } : {})}
          />
        </ComposeDraftTabContext.Provider>
      </PaneEventBusProvider>
    </FluentProvider>
  );
  await screen.findByRole('textbox');
  await wait(200);
  const { editor } = document.querySelector('.ProseMirror') as unknown as { editor: Editor };
  return {
    editor,
    leave: async () => {
      unmount();
      await wait(50);
    },
  };
}

const openWithInsertion = async (): ReturnType<typeof open> => {
  rows = [
    { key: 'b1@t1', bindingId: 'b1', turn: 1, disposition: 'compose', payload: { body_html: '<p>Drafted</p>' } },
    { key: 'b2@t2', bindingId: 'b2', turn: 2, disposition: 'compose', payload: { new_text: 'Inserted clause.' } },
  ];
  const page = await open(TYPED, LEDGER);
  expect(page.editor.getHTML()).toContain('Inserted clause.');
  return page;
};

describe.each([
  ['plain text', () => open(TYPED)],
  ['two spaces', () => open('<p>First.  Second.</p>')],
  ['a space at the end', () => open('<p>First. </p>')],
  ['an insertion that the ledger puts in again', openWithInsertion],
])('a tab with a draft that has %s', (_name, openTab) => {
  it('is saved when it is left without an edit', async () => {
    const { leave } = await openTab();
    await leave();
    expect(saves()).toBe(1);
  });

  it('is not saved over a newer draft of another window, which stays', async () => {
    const { leave } = await openTab();
    saveComposeDraft(ID, NEWER);
    await leave();
    expect(saves()).toBe(0);
    expect(stored()).toBe(NEWER);
  });

  it('is saved with what was typed here, which goes on beside a newer draft of another window', async () => {
    const { editor, leave } = await openTab();
    saveComposeDraft(ID, NEWER);
    act(() => void editor.commands.insertContentAt(1, 'X'));
    await leave();
    expect(saves()).toBe(1);
    expect(stored()).toBe(NEWER);
    expect(draftsOfTab(TAB)).toHaveLength(2);
    expect(draftsOfTab(TAB).map(({ html }) => html)).toEqual(
      expect.arrayContaining([NEWER, expect.stringContaining('X')])
    );
  });
});

it('a text that was written here is saved when the tab is left, unless another window has written since', async () => {
  const { editor, leave } = await open('<p>First.  Second.</p>');
  act(() => void editor.commands.insertContentAt(1, 'X'));
  act(() => void window.dispatchEvent(new Event('beforeunload', { cancelable: true })));
  expect(stored()).toContain('X');
  saveComposeDraft(ID, NEWER);
  await leave();
  expect(saves()).toBe(0);
  expect(stored()).toBe(NEWER);
});
