/**
 * quotedThread.test.tsx - an AI draft on a reply or forward, and the quoted email in the body.
 *
 * With the real rich-text editor: how it writes the quoted HTML decides whether the quote's first block is found. The AI
 * double returns its input, so a part of the quote that goes out with a rewrite would stand in the body twice.
 */
import * as React from 'react';
import { act, fireEvent, screen, waitFor } from '@testing-library/react';
import { $createParagraphNode, $createTextNode, $getRoot, type LexicalEditor, type RootNode } from 'lexical';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { EmailComposer } from '../EmailComposer';
import { splitAtQuotedThread } from '../quotedThread';
import type {
  IEmailAiDraftRequest,
  IEmailAiDraftResult,
  IEmailComposerHandle,
  IEmailComposerProps,
  ISourceCommunicationRecord,
} from '../EmailComposer.types';

const QUOTE =
  '<p><b>From:</b> Sender &lt;a@example.test&gt;<br><b>Sent:</b> 1/2/2027,  9:00 AM<br><b>Subject:</b> A &amp; B</p>' +
  '<blockquote><p>Older words</p><table><tr><td>cell one</td><td>cell two</td></tr></table></blockquote>';

const SOURCE: ISourceCommunicationRecord = {
  communicationId: 'c-1',
  from: 'a@example.test',
  to: ['b@example.test'],
  subject: 'S',
  body: '<div><p>Older words</p></div>',
  bodyFormat: 'HTML',
  sentAt: '2027-01-01T09:00:00Z',
};

type Draft = (req: IEmailAiDraftRequest) => Promise<IEmailAiDraftResult>;
const NEW_WORDS: Draft = async () => ({ text: '<p>New words</p>', isHtml: true });
const echo = () =>
  jest.fn<Promise<IEmailAiDraftResult>, [IEmailAiDraftRequest]>(async req => ({
    text: req.currentBody,
    isHtml: req.isHtml,
  }));

async function renderReply(overrides: Partial<IEmailComposerProps>, draft: Draft) {
  const ref = React.createRef<IEmailComposerHandle>();
  const { container } = renderWithProviders(
    <EmailComposer
      ref={ref}
      mode="reply"
      mount="page"
      authenticatedFetch={jest.fn() as unknown as IEmailComposerProps['authenticatedFetch']}
      onDraftWithAi={draft}
      {...overrides}
    />
  );
  const body = () => ref.current!.getState().body;
  /** Changes the editor's content the way typing does: in the editor, which then reports the new body. */
  const edit = async (change: (root: RootNode) => void) => {
    const root = container.querySelector('[contenteditable="true"]') as HTMLElement & {
      __lexicalEditor: LexicalEditor;
    };
    const applyChange = () => {
      $getRoot().selectStart();
      change($getRoot());
    };
    await act(async () => root.__lexicalEditor.update(applyChange, { discrete: true }));
  };
  return { body, edit, container };
}

const opened = (own: string, draft: Draft, more: Partial<IEmailComposerProps> = {}) =>
  renderReply({ initialBody: own + QUOTE, initialQuotedThread: QUOTE, ...more }, draft);

async function pick(action: string) {
  fireEvent.click(screen.getByRole('button', { name: /draft with ai/i }));
  fireEvent.click(await screen.findByRole('button', { name: /quick responses/i }));
  fireEvent.click(await screen.findByRole('menuitem', { name: action }));
}

async function prompt(instruction: string) {
  fireEvent.click(screen.getByRole('button', { name: /draft with ai/i }));
  fireEvent.change(await screen.findByRole('textbox', { name: /ai prompt/i }), { target: { value: instruction } });
  fireEvent.click(screen.getByRole('button', { name: 'Generate' }));
}

const settled = () => waitFor(() => expect(screen.getByRole('button', { name: /draft with ai/i })).toBeEnabled());
const textOf = (html: string) => new DOMParser().parseFromString(html, 'text/html').body.textContent ?? '';
const count = (html: string, words: string) => textOf(html).split(words).length - 1;

const paragraph = (text: string) => $createParagraphNode().append($createTextNode(text));
/** The block of the editor that starts with a text. */
const blockWith = (root: RootNode, text: string) =>
  root.getChildren().find(node => node.getTextContent().includes(text))!;

describe('AI draft on a reply, in the real editor', () => {
  it.each(['<p>My words</p>', '<p>My words</p><p></p>'])(
    'after a switch to plain text and back, a rewrite gets the text above the quote, and the quote stands once: %s',
    async own => {
      const draft = jest.fn(NEW_WORDS);
      const { body } = await opened(own, draft);
      await waitFor(() => expect(body()).toContain('editor-paragraph'));
      fireEvent.click(screen.getByRole('button', { name: 'Switch to plain text' }));
      fireEvent.click(await screen.findByRole('button', { name: 'Switch to rich text' }));
      await waitFor(() => expect(body()).toContain('editor-paragraph'));

      await pick('Make it concise');
      await waitFor(() => expect(draft).toHaveBeenCalledTimes(1));
      await settled();

      expect(textOf(draft.mock.calls[0][0].currentBody)).toBe('My words');
      expect(textOf(body())).toMatch(/^New words/);
      for (const quoted of ['From:', 'Subject: A & B', 'Older words']) expect(count(body(), quoted)).toBe(1);
      expect(count(body(), 'My words')).toBe(0);
    }
  );

  it.each(['Make it concise', 'Formal tone', 'Friendly tone', 'Fix grammar & tone'])(
    '%s: the AI gets the text above the quote, and the quote stands once below the draft, as it was',
    async action => {
      const draft = echo();
      const { body } = await opened('<p>My words</p><p></p>', draft);
      await waitFor(() => expect(body()).toContain('editor-paragraph'));
      const quoteBefore = body().slice(body().indexOf('<p', body().indexOf('My words')));

      await pick(action);
      await waitFor(() => expect(draft).toHaveBeenCalledTimes(1));
      await settled();

      expect(textOf(draft.mock.calls[0][0].currentBody)).toBe('My words');
      expect(count(body(), 'My words')).toBe(1);
      expect(count(body(), 'Older words')).toBe(1);
      expect(count(body(), 'From:')).toBe(1);
      expect(quoteBefore).toContain('cell two');
      expect(body().endsWith(quoteBefore.slice(quoteBefore.indexOf('<strong')))).toBe(true);
    }
  );

  it('the same draft asked for again changes nothing', async () => {
    const draft = echo();
    const { body } = await opened('<p>My words</p>', draft);

    // The composer puts "<p></p>" above the quote; the editor then writes the body in its own form.
    const written = () => waitFor(() => expect(body()).not.toContain('<p></p>'));

    await pick('Make it concise');
    await waitFor(() => expect(draft).toHaveBeenCalledTimes(1));
    await settled();
    await written();
    const once = body();
    await pick('Make it concise');
    await waitFor(() => expect(draft).toHaveBeenCalledTimes(2));
    await settled();
    await written();

    expect(count(body(), 'Older words')).toBe(1);
    expect(body()).toBe(once);
  });

  it.each(['reply', 'forward'] as const)('a %s opened from a source record keeps its quote once', async mode => {
    const draft = echo();
    const { body, edit } = await renderReply({ mode, sourceRecord: SOURCE }, draft);
    await edit(root => root.getFirstChildOrThrow().insertBefore(paragraph('My words')));

    await pick('Make it concise');
    await waitFor(() => expect(draft).toHaveBeenCalledTimes(1));
    await settled();

    expect(textOf(draft.mock.calls[0][0].currentBody)).toBe('My words');
    expect(count(body(), 'Older words')).toBe(1);
    expect(count(body(), 'My words')).toBe(1);
  });

  it('a free-text prompt sends the whole body, and the quote of the result is not added to the one that stands there', async () => {
    const draft = echo();
    const { body } = await opened('<p>My words</p>', draft);

    await prompt('Answer their question.');
    await waitFor(() => expect(draft).toHaveBeenCalledTimes(1));
    await settled();

    expect(draft.mock.calls[0][0]).toMatchObject({ intent: 'custom', userInstruction: 'Answer their question.' });
    expect(textOf(draft.mock.calls[0][0].currentBody)).toContain('Older words');
    expect(count(body(), 'My words')).toBe(1);
    expect(count(body(), 'From:')).toBe(1);
    expect(count(body(), 'Older words')).toBe(1);
  });

  it('a free-text prompt with nothing above the quote writes a message there', async () => {
    const { body } = await opened('<p></p><p></p>', NEW_WORDS);

    await prompt('Ask for a date.');
    await waitFor(() => expect(body()).toContain('New words'));

    expect(count(body(), 'Older words')).toBe(1);
  });

  it('a reply that ends with the quote: the answer stands once, and so does the quote, as it stands in the editor', async () => {
    const { body, edit } = await opened('<p>My words</p>', async () => ({
      text: `<p>Answer</p>${QUOTE}`,
      isHtml: true,
    }));
    await edit(root => blockWith(root, 'Older words').replace(paragraph('Only this is left')));

    await pick('Draft a reply');
    await waitFor(() => expect(body()).toContain('Answer'));
    await settled();

    expect(count(body(), 'Answer')).toBe(1);
    expect(count(body(), 'From:')).toBe(1);
    expect(count(body(), 'Only this is left')).toBe(1);
    expect(body()).not.toContain('Older words');
  });

  it('a result that is only the quote changes nothing, and the composer says that there is no draft', async () => {
    const draft = jest.fn<Promise<IEmailAiDraftResult>, [IEmailAiDraftRequest]>(async () => ({
      text: `<p></p>${QUOTE}`,
      isHtml: true,
    }));
    const { body } = await opened('<p>My words</p>', draft);
    await waitFor(() => expect(body()).toContain('editor-paragraph'));
    const before = body();

    await prompt('Answer their question.');

    expect(await screen.findByText('No draft was produced. Please try again.')).toBeInTheDocument();
    await settled();
    expect(draft).toHaveBeenCalledTimes(1);
    expect(body()).toBe(before);
  });

  it('a free-text prompt after the person took the quote out: it is not sent, and does not come back', async () => {
    const draft = echo();
    const { body, edit } = await opened('<p>My words</p>', draft);
    await edit(root =>
      root
        .getChildren()
        .slice(1)
        .forEach(node => node.remove())
    );

    await prompt('Answer their question.');
    await waitFor(() => expect(draft).toHaveBeenCalledTimes(1));
    await settled();

    expect(textOf(draft.mock.calls[0][0].currentBody)).toBe('My words');
    expect(textOf(body())).toBe('My words');
  });

  it('a result is not cut when no quote was sent', async () => {
    const { body, edit } = await opened('<p>My words</p>', async () => ({
      text: `<p>Answer</p>${QUOTE}`,
      isHtml: true,
    }));
    await edit(root =>
      root
        .getChildren()
        .slice(1)
        .forEach(node => node.remove())
    );

    await pick('Draft a reply');
    await waitFor(() => expect(body()).toContain('Answer'));
    await settled();

    expect(count(body(), 'Older words')).toBe(1);
  });

  it.each(['Draft a reply', 'Summarize the thread'])(
    '%s: the AI gets the whole body, and the quote stands once below the draft',
    async action => {
      const draft = jest.fn(NEW_WORDS);
      const { body } = await opened('<p>My words</p>', draft);

      await pick(action);
      await waitFor(() => expect(body()).toContain('New words'));

      expect(textOf(draft.mock.calls[0][0].currentBody)).toContain('Older words');
      expect(count(body(), 'Older words')).toBe(1);
      expect(count(body(), 'My words')).toBe(0);
    }
  );

  it.each(['Make it concise', 'Draft a reply'])('%s: a quote the person shortened stays as shortened', async action => {
    const draft = jest.fn(NEW_WORDS);
    const { body, edit } = await opened('<p>My words</p>', draft);
    await edit(root => blockWith(root, 'Older words').replace(paragraph('Only this is left')));

    await pick(action);
    await waitFor(() => expect(body()).toContain('New words'));
    await settled();

    expect(count(body(), 'From:')).toBe(1);
    expect(count(body(), 'Only this is left')).toBe(1);
    expect(body()).not.toContain('Older words');
    expect(body()).not.toContain('cell');
  });

  it.each(['Make it concise', 'Draft a reply'])('%s: a quote the person took out does not come back', async action => {
    const draft = echo();
    const { body, edit } = await opened('<p>My words</p>', draft);
    await edit(root =>
      root
        .getChildren()
        .slice(1)
        .forEach(node => node.remove())
    );

    await pick(action);
    await waitFor(() => expect(draft).toHaveBeenCalledTimes(1));
    await settled();

    expect(textOf(body())).toBe('My words');
  });

  it('a quote taken out while the AI was writing does not come back', async () => {
    let finish: (result: IEmailAiDraftResult) => void = () => undefined;
    const { body, edit } = await opened('<p>My words</p>', () => new Promise(resolve => (finish = resolve)));

    await pick('Make it concise');
    await edit(root =>
      root
        .getChildren()
        .slice(1)
        .forEach(node => node.remove())
    );
    await act(async () => finish({ text: '<p>New words</p>', isHtml: true }));

    expect(textOf(body())).toBe('New words');
  });

  it('with the first block of the quote changed, the AI gets everything and nothing is put back', async () => {
    const draft = echo();
    const { body, edit } = await opened('<p>My words</p>', draft);
    await edit(root => blockWith(root, 'From:').replace(paragraph('Typed in the quote From: Sender')));

    await pick('Make it concise');
    await waitFor(() => expect(draft).toHaveBeenCalledTimes(1));
    await settled();

    expect(textOf(draft.mock.calls[0][0].currentBody)).toContain('Older words');
    expect(count(body(), 'Older words')).toBe(1);
    expect(count(body(), 'From:')).toBe(1);
  });

  it('after a template replaced the body, no quote comes back', async () => {
    const draft = echo();
    const { body } = await opened('<p>My words</p>', draft, {
      onListEmailTemplates: jest.fn().mockResolvedValue([{ id: 't-1', name: 'Letter' }]),
      onRenderEmailTemplate: jest.fn().mockResolvedValue({ subject: 'T', body: '<p>Template words</p>', isHtml: true }),
    });
    fireEvent.click(screen.getByRole('button', { name: /apply template/i }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Letter' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Apply' }));
    await waitFor(() => expect(body()).toContain('Template words'));

    await pick('Make it concise');
    await waitFor(() => expect(draft).toHaveBeenCalledTimes(1));
    await settled();

    expect(textOf(body())).toBe('Template words');
  });

  it('a rewrite with nothing above the quote says so, and the AI is not asked', async () => {
    const draft = echo();
    const { body } = await opened('<p></p><p></p>', draft);
    await waitFor(() => expect(body()).toContain('editor-paragraph'));
    const before = body();

    await pick('Make it concise');

    expect(await screen.findByText('Message body is required.')).toBeInTheDocument();
    expect(draft).not.toHaveBeenCalled();
    expect(body()).toBe(before);
    await settled();
  });

  it('a body switched to plain text while the AI was writing keeps the quote once below the draft', async () => {
    let finish: (result: IEmailAiDraftResult) => void = () => undefined;
    const { body } = await opened('<p>My words</p><p></p>', () => new Promise(resolve => (finish = resolve)));

    await pick('Make it concise');
    fireEvent.click(screen.getByRole('button', { name: 'Switch to plain text' }));
    await waitFor(() => expect(body()).not.toContain('<p'));
    await act(async () => finish({ text: '<p>New words</p>', isHtml: true }));

    await waitFor(() => expect(body()).toContain('editor-paragraph'));
    expect(textOf(body()).startsWith('New words')).toBe(true);
    expect(count(body(), 'My words')).toBe(0);
    expect(count(body(), 'From: Sender <a@example.test>')).toBe(1);
    expect(count(body(), 'Older words')).toBe(1);
  });

  it.each([
    [true, 1],
    [false, 0],
  ])(
    'the composer says that formatting was left out when the draft says so (%s)',
    async (formattingLeftOut, notices) => {
      const { body } = await opened('<p>My words</p>', async () => ({
        text: '<p>New words</p>',
        isHtml: true,
        formattingLeftOut,
      }));

      await pick('Make it concise');
      await waitFor(() => expect(body()).toContain('New words'));
      await settled();

      expect(screen.queryAllByText('Some formatting was left out of the draft.')).toHaveLength(notices);
    }
  );
});

describe('splitAtQuotedThread', () => {
  it.each([
    ['no quote', '<p>x</p>', undefined],
    ['a quote without text', '<p>x</p>', '<p></p>'],
    ['the start inside a line', '<p>x From: a</p>', '<p>From: a</p>'],
  ])('%s: null', (_name, body, quoted) => {
    expect(splitAtQuotedThread(body, 'HTML', quoted)).toBeNull();
  });

  it('a plain-text quote is found in plain text and in rich text', () => {
    const quoted = 'On 1/2/2027, Sender <a@example.test> wrote:\n\nOlder words';

    expect(splitAtQuotedThread(`x\n\n${quoted}\n`, 'PlainText', quoted)).toEqual({ above: 'x', quoted: `${quoted}\n` });
    expect(
      splitAtQuotedThread(
        '<p>x</p><p>On 1/2/2027, Sender &lt;a@example.test&gt; wrote:</p><p>Older</p>',
        'HTML',
        quoted
      )
    ).toEqual({ above: '<p>x</p>', quoted: '<p>On 1/2/2027, Sender &lt;a@example.test&gt; wrote:</p><p>Older</p>' });
  });

  it('the first of two blocks with the same words starts the quote', () => {
    expect(splitAtQuotedThread('<p>x</p><p>Q</p><p>y</p><p>Q</p>', 'HTML', '<p>Q</p>')).toEqual({
      above: '<p>x</p>',
      quoted: '<p>Q</p><p>y</p><p>Q</p>',
    });
  });
});

describe('splitAtQuotedThread, the quote inside a paragraph', () => {
  const HEADER = '<p><b>From:</b> A<br><b>Subject:</b> S</p>';
  const split = (html: string) => splitAtQuotedThread(html, 'HTML', HEADER + '<p>Older</p>');

  it('splits the paragraph at the line where the quote starts', () =>
    expect(split('<p>Hi<br>there<br><br>From: A<br>Subject: S<br>Older</p><p>More</p>')).toEqual({
      above: '<p>Hi<br>there</p>',
      quoted: '<p>From: A<br>Subject: S<br>Older</p><p>More</p>',
    }));

  it('works in the parsed document only: no node of the markup belongs to the page', () => {
    const inPage: string[] = [];
    const note = (node: Node) => {
      if (node.ownerDocument === document) inPage.push(node.nodeName);
    };
    const spies = [
      jest.spyOn(document, 'createElement'),
      jest.spyOn(document, 'importNode'),
      jest.spyOn(document, 'adoptNode'),
    ];
    const realClone = Node.prototype.cloneNode;
    const clone = jest.spyOn(Node.prototype, 'cloneNode').mockImplementation(function (this: Node, deep?: boolean) {
      const copy = realClone.call(this, deep);
      note(copy);
      return copy;
    });
    const realAppend = Element.prototype.append;
    const append = jest.spyOn(Element.prototype, 'append').mockImplementation(function (this: Element, ...nodes) {
      note(this);
      realAppend.apply(this, nodes);
    });
    try {
      const parts = split('<p><img src="x" onerror="void 0">Hi<br>From: A<br>Subject: S<br>Older</p>');
      expect(parts?.above).toBe('<p><img src="x" onerror="void 0">Hi</p>');
      expect(inPage).toEqual([]);
      spies.forEach(spy => expect(spy).not.toHaveBeenCalled());
    } finally {
      [...spies, clone, append].forEach(spy => spy.mockRestore());
    }
  });

  it('reads a paragraph of many lines', () => {
    const lines = Array.from({ length: 20_000 }, (_, n) => `line ${n}`).join('<br>');
    expect(split(`<p>${lines}</p>`)).toBeNull();
  });

  it('takes a paragraph that starts with the quote as the quote', () =>
    expect(split('<p>Hi</p><p>From: A<br>Subject: S<br>Older</p>')).toEqual({
      above: '<p>Hi</p>',
      quoted: '<p>From: A<br>Subject: S<br>Older</p>',
    }));

  it.each([
    '<p>Hi<br>From: A<br>Older</p>',
    '<p>Hi<br>Not From: A<br>Subject: S</p>',
    '<p>Hi<br>From: A<br>Subject: S, more</p>',
  ])('finds no quote where its first lines do not stand: %s', html => expect(split(html)).toBeNull());
});
