/** The elements an answer may have, with the real parser and DOMPurify: text, headings, lists, tables, code, emphasis, links. */

import { marked } from 'marked';
import { MODEL_ELEMENTS, showOtherElementsAsText } from '../modelHtml';
import { renderMarkdown } from '../renderMarkdown';
import { loadingParts, OTHER_ELEMENTS, PICTURES_IN_A_LINK, requestsDuring } from './modelTextSamples';

const show = (markdown: string): HTMLElement => {
  const host = document.createElement('div');
  host.innerHTML = renderMarkdown(markdown);
  return host;
};
const namesIn = (root: ParentNode): string[] => Array.from(root.querySelectorAll('*'), ({ localName }) => localName);

describe('another element is shown as text', () => {
  it.each(OTHER_ELEMENTS)('%s', (_name, markdown, reads) => {
    const host = show(markdown);
    expect(host.textContent).toContain(reads);
    expect(loadingParts(host)).toEqual([]);
    expect(MODEL_ELEMENTS).toEqual(expect.arrayContaining(namesIn(host)));
  });

  it.each(OTHER_ELEMENTS)('nothing is requested while %s is rendered', (_name, markdown) => {
    expect(requestsDuring(() => void renderMarkdown(markdown))).toEqual([]);
  });

  it.each(PICTURES_IN_A_LINK)('%s in a link: the link stays and the picture is its text', (_name, markdown, reads) => {
    const host = show(markdown);
    const links = host.querySelectorAll('a');
    expect(links).toHaveLength(1);
    expect(links[0].getAttribute('href')).toBe('https://example.com/page');
    expect(links[0].textContent).toBe(reads);
    expect(loadingParts(host)).toEqual([]);
  });

  it('the address of a picture is not a link', () => {
    expect(show('![A](https://example.com/a.png)').querySelector('a')).toBeNull();
  });

  it('a style attribute is left out', () => {
    const host = show('<p style="background:url(https://example.com/a.png)">Text</p>');
    expect(host.querySelector('p')?.attributes).toHaveLength(0);
    expect(host.textContent).toContain('Text');
  });

  it('a comment shows nothing', () => {
    expect(show('a <!-- b --> c').textContent?.trim()).toBe('a  c');
  });
});

describe('the elements on the list', () => {
  it.each<[string, string, string]>([
    ['headings', '# One\n\n## Two', '<h1>One</h1>\n<h2>Two</h2>\n'],
    ['emphasis', '**b** *i* ~~s~~', '<p><strong>b</strong> <em>i</em> <del>s</del></p>\n'],
    ['<br> and <u>', 'a<br>b<BR/><u>c</u>', '<p>a<br>b<br><u>c</u></p>\n'],
    ['a single newline', 'a\nb', '<p>a<br>b</p>\n'],
    ['lists', '1. a\n2. b\n   - c', '<ol>\n<li>a</li>\n<li>b<ul>\n<li>c</li>\n</ul>\n</li>\n</ol>\n'],
    ['a task list', '- [x] done\n- [ ] open', '<ul>\n<li> done</li>\n<li> open</li>\n</ul>\n'],
    [
      'a table',
      '| a | b |\n|:--|--:|\n| 1 | `<img>` |',
      '<table>\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n' +
        '<tbody><tr>\n<td>1</td>\n<td><code>&lt;img&gt;</code></td>\n</tr>\n</tbody></table>\n',
    ],
    [
      'a code block with such text',
      '```html\n<img src="https://example.com/a.png">\n![a](https://example.com/b.png)\n```',
      '<pre><code class="language-html">&lt;img src="https://example.com/a.png"&gt;\n![a](https://example.com/b.png)\n</code></pre>\n',
    ],
    [
      'a link with a title',
      '[a](https://example.com/?x=1&y=2 "t")',
      '<p><a href="https://example.com/?x=1&amp;y=2" title="t" target="_blank" rel="noopener noreferrer">a</a></p>\n',
    ],
    [
      'a bare address',
      'https://example.com/a',
      '<p><a href="https://example.com/a" target="_blank" rel="noopener noreferrer">https://example.com/a</a></p>\n',
    ],
    ['citation markers and signs', '5 < 6 & 7 [1]', '<p>5 &lt; 6 &amp; 7 [1]</p>\n'],
  ])('%s', (_name, markdown, html) => {
    expect(renderMarkdown(markdown)).toBe(`<div class="sprk-markdown">${html}</div>`);
  });
});

it('another user of the parser keeps its own output', () => {
  renderMarkdown('![A](https://example.com/a.png)');
  expect(marked.parse('![A](a.png) [b](c)')).toBe('<p><img src="a.png" alt="A"> <a href="c">b</a></p>\n');
});

it('another user of the parser does not change this output', () => {
  const before = renderMarkdown('![A](https://example.com/a.png)');
  marked.use({ renderer: { image: () => '<img src="a.png">' } });
  expect(renderMarkdown('![A](https://example.com/a.png)')).toBe(before);
});

describe('showOtherElementsAsText', () => {
  it('leaves HTML of the listed elements as it is, with its attributes', () => {
    const html =
      '<h1>T</h1><table><tr><td colspan="2" style="text-align:right">1 &lt; 2</td></tr></table><p>a<br/></p>';
    expect(showOtherElementsAsText(html)).toBe(html);
  });

  it.each(['<a ', '<a b="', '<!--', '<', '<img ', ' b="c"'])('is fast for a long text of %j', part => {
    const text = `<a${part.repeat(50_000)}`;
    const start = performance.now();
    showOtherElementsAsText(text);
    expect(performance.now() - start).toBeLessThan(2_000);
  });
});
