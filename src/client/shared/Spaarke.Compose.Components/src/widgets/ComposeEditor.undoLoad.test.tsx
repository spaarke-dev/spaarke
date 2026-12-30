/** Undo in the real editor does not go back past the load of a document. */

import * as React from 'react';
import { act, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { PaneEventBusProvider } from '@spaarke/ai-widgets/events';
import type { Editor } from '@tiptap/react';
import { ComposeEditor, type ComposeEditorProps } from './ComposeEditor';

jest.mock('@spaarke/auth', () => ({
  useAuth: () => ({
    isAuthenticated: true,
    getAccessToken: async () => 'test-access-token',
    authenticatedFetch: jest.fn(),
    tenantId: 'test-tenant',
    logout: jest.fn(),
  }),
}));

const page = (props: Partial<ComposeEditorProps>): React.JSX.Element => (
  <FluentProvider theme={webLightTheme}>
    <PaneEventBusProvider>
      <ComposeEditor docxBytes={null} sessionId="session-4951" {...props} />
    </PaneEventBusProvider>
  </FluentProvider>
);

/** TipTap puts the editor on its DOM node. */
const editorOf = async (): Promise<Editor> =>
  ((await screen.findByRole('textbox')) as unknown as { editor: Editor }).editor;

const wordBytes = (): ArrayBuffer => new Uint8Array([0x50, 0x4b, 0x03, 0x04, ...new Array<number>(60).fill(0)]).buffer;

const LOADS: Array<[string, Partial<ComposeEditorProps>]> = [
  ['a draft', { initialHtml: '<p>Loaded text</p>' }],
  [
    'an uploaded file',
    {
      docxBytes: wordBytes(),
      documentRef: { speDriveItemId: '', fileName: 'Upload.docx' },
      projection: {
        canEdit: true,
        status: 'success',
        html: '<p data-paraid="11111111">Loaded text</p>',
        warnings: [],
      } as unknown as ComposeEditorProps['projection'],
    },
  ],
];

describe('undo after a load', () => {
  it.each(LOADS)('keeps the text of %s', async (_name, props) => {
    render(page(props));
    const editor = await editorOf();
    await waitFor(() => expect(editor.getText()).toContain('Loaded text'));

    act(() => void editor.commands.undo());

    expect(editor.getText()).toContain('Loaded text');
  });

  it.each(LOADS)('takes back only what was typed in %s, and redo brings that back', async (_name, props) => {
    render(page(props));
    const editor = await editorOf();
    await waitFor(() => expect(editor.getText()).toContain('Loaded text'));

    act(() => void editor.commands.insertContentAt(1, 'Typed '));
    expect(editor.getText()).toContain('Typed Loaded text');
    act(() => void editor.commands.undo());
    expect(editor.getText()).toBe('Loaded text');
    act(() => void editor.commands.undo());
    expect(editor.getText()).toBe('Loaded text');
    act(() => void editor.commands.redo());
    expect(editor.getText()).toContain('Typed Loaded text');
  });

  it('does not bring back the document that was shown before', async () => {
    const { rerender } = render(page({ initialHtml: '<p>First text</p>' }));
    const editor = await editorOf();
    await waitFor(() => expect(editor.getText()).toContain('First text'));
    rerender(page({ initialHtml: '<p>Second text</p>' }));
    await waitFor(() => expect(editor.getText()).toContain('Second text'));

    act(() => void editor.commands.undo());

    expect(editor.getText()).toBe('Second text');
  });
});
