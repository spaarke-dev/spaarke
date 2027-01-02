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

/**
 * Where the quote starts inside a block: 0 for the block's own start, else the index of the child after a line break. -1 when
 * it does not start there. A body that was plain text has the person's text and the quote as lines of one paragraph.
 */
function startInBlock(block: Node, start: string[]): number {
  const shown: { text: string; child: number }[] = [];
  let line = document.createElement('span');
  let child = 0;
  const endLine = () => linesOf(line).forEach((text, n) => shown.push({ text, child: n === 0 ? child : -1 }));
  Array.from(block.childNodes).forEach((node, index) => {
    if (node.nodeName === 'BR') {
      endLine();
      line = document.createElement('span');
      child = index + 1;
    } else {
      line.append(node.cloneNode(true));
    }
  });
  endLine();
  const first = shown.findIndex((at, i) => at.child >= 0 && start.every((text, n) => shown[i + n]?.text === text));
  return first < 0 ? -1 : shown[first].child;
}

/** Takes the children before `index` out of `block`, as a block of their own; null when they show no text. */
function takeLinesAbove(block: Element, index: number): Element | null {
  const above = block.cloneNode(false) as Element;
  above.append(...Array.from(block.childNodes).slice(0, index));
  while (above.lastChild && linesOf(above.lastChild).length === 0) above.lastChild.remove();
  return above.hasChildNodes() ? above : null;
}

function splitHtml(body: string, start: string[]): IBodyParts | null {
  const holder = parseBody(body);
  const nodes = Array.from(holder.childNodes);
  const isWhole = (node: Node) => linesOf(node).join(' ') === start.join(' ');
  const first = nodes.findIndex(node => isWhole(node) || (node instanceof Element && startInBlock(node, start) >= 0));
  if (first < 0) return null;

  const above = nodes.slice(0, first);
  const block = nodes[first];
  if (!isWhole(block)) {
    const head = takeLinesAbove(block as Element, startInBlock(block, start));
    if (head) above.push(head);
  }
  const htmlOf = (part: ChildNode[]): string => {
    holder.replaceChildren(...part);
    return holder.innerHTML;
  };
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
 * plain text, or inside a paragraph, its first lines with those words). Null when there is no such block: the quote was
 * taken out, the body was replaced, or the quote's first block was changed.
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
