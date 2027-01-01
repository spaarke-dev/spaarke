/**
 * quotedThread.ts - finds the quoted email in the composer's current body.
 *
 * The quote is part of the body the person edits, so its text is read from there and never from the quote the composer was
 * opened with: that one only says which block it starts with. Everything from that block to the end is the quote.
 *
 * No Xrm, no React (ADR-012).
 */
import type { EmailComposerBodyFormat } from './EmailComposer.types';

/** A body in two parts, both in the body's own format. */
export interface IBodyParts {
  /** What stands above the quote, without the blank lines at its end. Empty when that shows no text. */
  above: string;
  /** The quote as it stands in the body. */
  quoted: string;
}

const LINE_ELEMENTS = new Set(
  'ADDRESS BLOCKQUOTE DD DIV DL DT H1 H2 H3 H4 H5 H6 HR LI OL P PRE TABLE TBODY TD TFOOT TH THEAD TR UL'.split(' ')
);

/** Words of a text, one space between them. */
const words = (text: string): string => text.replace(/\s+/g, ' ').trim();

// DOMParser builds an inert document: nothing in the markup runs.
const parseBody = (html: string): HTMLElement => new DOMParser().parseFromString(html, 'text/html').body;

/** The lines a node shows, each as its words; a line without text is left out. */
function linesOf(node: Node): string[] {
  const textOf = (n: Node): string => {
    if (n.nodeType === Node.TEXT_NODE) return (n.textContent ?? '').replace(/\s+/g, ' ');
    if (n.nodeType !== Node.ELEMENT_NODE) return '';
    const tag = (n as Element).tagName;
    if (tag === 'BR') return '\n';
    const inner = Array.from(n.childNodes).map(textOf).join('');
    return LINE_ELEMENTS.has(tag) ? `\n${inner}\n` : inner;
  };
  return textOf(node).split('\n').map(words).filter(Boolean);
}

/** The lines of the first block of a quote that shows text. A quote in HTML starts with a tag. */
function firstBlockOf(quotedThread: string): string[] {
  if (/^\s*<[a-z]/i.test(quotedThread)) {
    return (
      Array.from(parseBody(quotedThread).childNodes)
        .map(linesOf)
        .find(lines => lines.length > 0) ?? []
    );
  }
  return quotedThread
    .trim()
    .split(/\n\s*\n/)[0]
    .split('\n')
    .map(words)
    .filter(Boolean);
}

function splitHtml(body: string, start: string[]): IBodyParts | null {
  const holder = parseBody(body);
  const nodes = Array.from(holder.childNodes);
  const first = nodes.findIndex(node => linesOf(node).join(' ') === start.join(' '));
  if (first < 0) return null;

  const htmlOf = (part: ChildNode[]): string => {
    holder.replaceChildren(...part);
    return holder.innerHTML;
  };
  const above = nodes.slice(0, first);
  while (above.length > 0 && linesOf(above[above.length - 1]).length === 0) above.pop();
  return { above: htmlOf(above), quoted: htmlOf(nodes.slice(first)) };
}

function splitPlainText(body: string, start: string[]): IBodyParts | null {
  const lines = body.split('\n');
  const shown = lines.map((line, index) => ({ text: words(line), index })).filter(line => line.text !== '');
  const first = shown.findIndex((_, i) => start.every((text, n) => shown[i + n]?.text === text));
  if (first < 0) return null;

  const { index } = shown[first];
  return { above: lines.slice(0, index).join('\n').trimEnd(), quoted: lines.slice(index).join('\n') };
}

/**
 * The body split at the quoted email: at its first block whose words are those of the first block of `quotedThread` (in
 * plain text, its first lines with those words). Null when there is no such block: the quote was taken out, the body was
 * replaced, or the quote's first block was changed.
 */
export function splitAtQuotedThread(
  body: string,
  bodyFormat: EmailComposerBodyFormat,
  quotedThread: string | undefined
): IBodyParts | null {
  const start = quotedThread ? firstBlockOf(quotedThread) : [];
  if (start.length === 0) return null;
  return bodyFormat === 'HTML' ? splitHtml(body, start) : splitPlainText(body, start);
}
