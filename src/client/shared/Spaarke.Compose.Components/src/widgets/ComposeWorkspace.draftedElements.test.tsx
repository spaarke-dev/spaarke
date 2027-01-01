/**
 * ComposeWorkspace.draftedElements.test.tsx — the elements of a document that was drafted by the model, in the real editor: a
 * picture is shown as text. A picture in what the person wrote or pasted stays a picture.
 */

import * as React from 'react';
import { act, render, screen } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { PaneEventBusProvider } from '@spaarke/ai-widgets/events';
import type { Editor } from '@tiptap/react';
import { ComposeDraftTabContext } from '../context/composeDraftTab';
import { signInAs } from '../__tests__/helpers/signedInPerson';
import { saveComposeDraft } from './composeDraftStore';
import { plainStyleValue } from './composeIndentExtension';
import { persistActiveComposeLogicalId } from './composeIdentity';
import { ComposeWorkspace } from './ComposeWorkspace';

let rows: object[] = [];
const mockFetch = jest.fn(async (url: string): Promise<Response> => {
  if (url.includes('/compose-outputs')) return { ok: true, status: 200, json: async () => rows } as unknown as Response;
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

const TAB = 'tab-1';
const LEDGER = { ledgerRef: 'b1@t1', sessionId: 'chat-1' };
const PICTURE = '<img src="https://example.com/a.png" alt="Plan">';
const PASTED = '<p>Written.</p><img src="data:image/png;base64,iVBORw0KGgo=">';
const LOADS =
  'img:not(.ProseMirror-separator), svg image, video, audio, iframe, object, [srcset], [poster], [style*="url("]';

beforeEach(() => {
  window.localStorage.clear();
  window.sessionStorage.clear();
  signInAs('person-1');
});

/** Open the tab. Returns the editor, its surface, and the parts that would load something at any moment on the way. */
async function open(draftRef: React.ComponentProps<typeof ComposeWorkspace>['initialDraftRef']) {
  const loading: string[] = [];
  const observer = new MutationObserver(records => {
    for (const node of records.flatMap(({ addedNodes }) => Array.from(addedNodes))) {
      if (!(node instanceof Element) || !node.closest('.ProseMirror')) continue;
      const parts = [...(node.matches(LOADS) ? [node] : []), ...Array.from(node.querySelectorAll(LOADS))];
      loading.push(...parts.map(({ outerHTML }) => outerHTML));
    }
  });
  observer.observe(document.body, { childList: true, subtree: true });
  render(
    <FluentProvider theme={webLightTheme}>
      <PaneEventBusProvider>
        <ComposeDraftTabContext.Provider value={TAB}>
          <ComposeWorkspace
            bffBaseUrl="https://bff.example.test"
            driveId=""
            tenantId="test-tenant"
            initialDraftRef={draftRef}
          />
        </ComposeDraftTabContext.Provider>
      </PaneEventBusProvider>
    </FluentProvider>
  );
  await screen.findByRole('textbox');
  await act(async () => void (await new Promise(resolve => setTimeout(resolve, 200))));
  observer.disconnect();
  const surface = document.querySelector('.ProseMirror') as HTMLElement & { editor: Editor };
  return { surface, editor: surface.editor, loading };
}

const openDrafted = (html: string): ReturnType<typeof open> => {
  rows = [
    { key: 'b1@t1', bindingId: 'b1', turn: 1, disposition: 'compose', payload: { title: 'Memo', body_html: html } },
  ];
  return open(LEDGER);
};

it.each([
  ['a picture', PICTURE],
  ['a picture in a paragraph', `<p>See ${PICTURE} here.</p>`],
  ['a data: picture', '<img src="data:image/png;base64,iVBORw0KGgo=">'],
  [
    'a picture with srcset',
    '<picture><source srcset="https://example.com/b.png"><img srcset="https://example.com/a.png 2x"></picture>',
  ],
  ['<svg>', '<svg><image href="https://example.com/a.png"></image></svg>'],
  ['<video> with a poster', '<video poster="https://example.com/a.png"></video>'],
  ['<iframe>', '<iframe src="https://example.com/"></iframe>'],
  ['<object>', '<object data="https://example.com/"></object>'],
  ['an unknown element', '<made-up x="1">Inner</made-up>'],
])('a drafted document shows %s as text', async (_name, html) => {
  const { surface, editor, loading } = await openDrafted(`<h1>Memo</h1>${html}<p>End.</p>`);
  expect(surface.querySelectorAll(LOADS)).toHaveLength(0);
  expect(loading).toEqual([]);
  expect(editor.getText()).toContain(html.replace(/^<p>|<\/p>$/g, ''));
  expect(editor.getText()).toContain('End.');
  expect(editor.getHTML()).not.toContain('<img');
});

it('a style attribute of a drafted document loads nothing', async () => {
  const { surface, loading } = await openDrafted('<p style="background:url(https://example.com/a.png)">Text</p>');
  expect(surface.textContent).toBe('Text');
  expect(loading).toEqual([]);
  expect(surface.innerHTML).not.toContain('url(');
});

it.each(['1.5', '36pt', '-18pt', '0', '.5in', '12.25px', '120%', 'normal', 'auto'])('the indent or spacing value %s is kept', value => {
  expect(plainStyleValue(value)).toBe(value);
});

it.each([
  '',
  'var(--a,(;background:url(//example.com/a.png);z:0))',
  'calc(1px + 2px)',
  '1px;color:red',
  '1px 2px',
  'url(//example.com/a.png)',
  '1px\n;',
  'v\\61r(--a)',
])('the indent or spacing value %j is not', value => {
  expect(plainStyleValue(value)).toBeNull();
});

it('a drafted document keeps its plain spacing, and no other value', async () => {
  const nested = 'var(--a,(;background:url(//example.com/a.png);z:0))';
  const { surface, loading } = await openDrafted(
    `<p style="margin-left: 36pt; line-height: 1.5">One</p><p style="margin-left:${nested};line-height:var(--b,(;margin-left:0))">Two</p>`
  );
  expect(surface.textContent).toBe('OneTwo');
  expect(surface.innerHTML).toContain('margin-left: 36pt');
  expect(surface.innerHTML).not.toMatch(/url\(|var\(/);
  expect(loading).toEqual([]);
});

it('a drafted document keeps its headings, lists, tables, emphasis and links', async () => {
  const { editor } = await openDrafted(
    '<h2>Terms</h2><p>A <strong>b</strong> <em>i</em> <u>u</u><br>c</p><ul><li><p>One</p></li></ul><ol><li><p>Two</p></li></ol>' +
      '<table><tbody><tr><th>Name</th><td colspan="2">Value</td></tr></tbody></table>' +
      '<p style="text-align: center"><a href="https://example.com/">Link</a></p>'
  );
  const html = editor.getHTML();
  for (const part of [
    'Terms</h2>',
    '<strong>b</strong>',
    '<em>i</em>',
    '<u>u</u>',
    '<br>',
    '<ul>',
    '<ol>',
    '<th',
    'colspan="2"',
  ])
    expect(html).toContain(part);
  expect(html).toContain('text-align: center');
  expect(html).toContain('href="https://example.com/"');
  expect(editor.getText()).not.toContain('<');
});

it("a picture in the person's own text stays, in a tab that opens with that text", async () => {
  const { surface } = await open({ html: PASTED });
  expect(surface.querySelector('img:not(.ProseMirror-separator)')?.getAttribute('src')).toMatch(/^data:image/);
});

it("a picture in the person's own text stays, in a tab that was opened with a drafted document", async () => {
  rows = [{ key: 'b1@t1', bindingId: 'b1', turn: 1, disposition: 'compose', payload: { body_html: PICTURE } }];
  persistActiveComposeLogicalId('draft-1', TAB, `ledger:${LEDGER.sessionId}:${LEDGER.ledgerRef}`);
  saveComposeDraft('draft-1', PASTED);
  const { surface } = await open(LEDGER);
  expect(surface.textContent).toContain('Written.');
  expect(surface.querySelector('img:not(.ProseMirror-separator)')?.getAttribute('src')).toMatch(/^data:image/);
});
