/**
 * summarizeRouting — the transcript lines about the session files of a dispatched result.
 */

// The real parser, not the jest stub: the transcript is rendered by the chat's own `renderMarkdown`.
jest.mock('marked', () => jest.requireActual('../../../../node_modules/marked/lib/marked.umd.js'));

import { renderMarkdown } from '@spaarke/ui-components/services/renderMarkdown';
import {
  addSourceFileLines,
  buildComposeAttachedToAssistantMessage,
  makeSavedToDmsMessage,
} from '../summarizeRouting';
import { buildFilesNotAddedMessage } from '../useAttachments';

describe('addSourceFileLines', () => {
  it('heads a summary with the files it was made from and follows it with each note', () => {
    expect(
      addSourceFileLines('The summary.', {
        consumerType: 'chat-summarize',
        sourceFiles: ['lease.pdf', 'annex.pdf'],
        fileNotes: ['First note.', 'Second note.'],
      })
    ).toBe('Summary of **lease.pdf**, **annex.pdf**\n\nThe summary.\n\nFirst note.\n\nSecond note.');
  });

  it('keeps the markdown characters of a file name as they are written', () => {
    expect(
      addSourceFileLines('Text.', { consumerType: 'chat-summarize', sourceFiles: ['a*b_[1].pdf'] })
    ).toBe('Summary of **a\\*b\\_\\[1\\].pdf**\n\nText.');
  });

  it('shows only the notes for another consumer type', () => {
    expect(
      addSourceFileLines('Text.', { consumerType: 'draft-memo', sourceFiles: ['lease.pdf'], fileNotes: ['A note.'] })
    ).toBe('Text.\n\nA note.');
  });

  it('leaves a result without session files as it is', () => {
    expect(addSourceFileLines('Text.', { consumerType: 'chat-summarize' })).toBe('Text.');
  });
});

describe('a file name as the chat renders it', () => {
  const render = (markdown: string): HTMLElement => {
    const host = document.createElement('div');
    host.innerHTML = renderMarkdown(markdown);
    return host;
  };

  it('is rendered by the real parser, which links a bare address', () => {
    expect(render('www.example.com').querySelector('a')).not.toBeNull();
  });

  it.each<[string, string]>([
    ['www.example.com.pdf', 'www.example.com.pdf'],
    ['WWW.Example.com.pdf', 'WWW.Example.com.pdf'],
    ['a@example.com.pdf', 'a@example.com.pdf'],
    ['https://example.com/a.pdf', 'https://example.com/a.pdf'],
    ['ftp://example.com/a.pdf', 'ftp://example.com/a.pdf'],
    ['mailto:a@example.com', 'mailto:a@example.com'],
    ['![x](https://example.com/i.png).pdf', '![x](https://example.com/i.png).pdf'],
    ['<script>x</script><img src=x>.pdf', '<script>x</script><img src=x>.pdf'],
    ['a\n# b.pdf', 'a # b.pdf'],
    ['a\r\n===\r\n\r\n# b\u0000\u2028c.pdf', 'a === # b c.pdf'],
  ])('reads as the name %j, with no link or other markup', (name, shown) => {
    const host = render(
      addSourceFileLines('Text.', {
        consumerType: 'chat-summarize',
        sourceFiles: [name],
        fileNotes: [`A note about "${name}".`],
      })
    );

    expect(host.querySelector('a, h1, h2, img, script, br')).toBeNull();
    expect(host.querySelector('strong')?.textContent).toBe(shown);
    expect(Array.from(host.querySelectorAll('p'), p => p.textContent)).toEqual([
      `Summary of ${shown}`,
      'Text.',
      `A note about "${shown}".`,
    ]);
  });

  const NAME = 'www.example.com_[a](b).pdf';

  it.each<[string, string]>([
    ['a file opened in Compose', buildComposeAttachedToAssistantMessage(NAME)],
    ['a saved file', makeSavedToDmsMessage(NAME, 'd1').content],
    ['a file that was not added', buildFilesNotAddedMessage([NAME], false)],
  ])('reads as the name in the line for %s', (_line, content) => {
    const host = render(content);

    expect(host.querySelector('a, em')).toBeNull();
    expect(host.textContent).toContain(NAME);
  });
});
