/**
 * The HTML elements a text written by a model may become, in one place for every surface that shows such a text as HTML:
 * {@link renderMarkdown} (chat answers and their cards) and the Compose editor's drafted documents.
 *
 * @module modelHtml
 * @see ADR-012 — shared component library
 */

/** Text, headings, lists, tables, code, emphasis and links. */
export const MODEL_ELEMENTS: readonly string[] = [
  'h1',
  'h2',
  'h3',
  'h4',
  'h5',
  'h6',
  'p',
  'br',
  'hr',
  'strong',
  'b',
  'em',
  'i',
  'u',
  's',
  'strike',
  'del',
  'sub',
  'sup',
  'mark',
  'a',
  'ul',
  'ol',
  'li',
  'code',
  'pre',
  'blockquote',
  'table',
  'caption',
  'colgroup',
  'col',
  'thead',
  'tbody',
  'tfoot',
  'tr',
  'th',
  'td',
  'div',
  'span',
];

/**
 * An HTML comment, a complete tag, or a `<` that starts neither. A tag is matched only when it is written the way every HTML
 * parser ends it at the same character; between its parts only HTML's own white space counts, which is less than `\s`. No part
 * of a tag outside quotes goes past the next `<`, and no comment past the next `<!--`, so a long text with many of them is fast.
 */
const MARKUP =
  /<!--(?!-?>)(?:(?!<!--)[\s\S])*?--!?>|<\/?([a-z][^\t\n\f\r />"'=<]*)(?:[\t\n\f\r ]+[^\t\n\f\r />"'=<]+(?:[\t\n\f\r ]*=[\t\n\f\r ]*(?:"[^"]*"|'[^']*'|[^\t\n\f\r >"'=<`]+))?)*[\t\n\f\r ]*\/?>|</gi;

/**
 * `html` with every element that is not on {@link MODEL_ELEMENTS} shown as the text it was written as, and its content as usual.
 * Elements on the list keep their attributes: the caller decides about those (DOMPurify in `renderMarkdown`, the editor's schema
 * in Compose). A comment has nothing to show and is left out.
 */
export function showOtherElementsAsText(html: string): string {
  return html.replace(MARKUP, (markup: string, name: string | undefined) => {
    if (markup.startsWith('<!--')) return '';
    if (name && MODEL_ELEMENTS.includes(name.toLowerCase())) return markup;
    return markup.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
  });
}
