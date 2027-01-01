/** Texts a model may write, and what observes the page while they are shown. Used by the renderer's and the chat's tests. */

const PICTURE = 'https://example.com/a.png';

/** Name, text, and what the finished text reads as (a part of it). None of these becomes an element. */
export const OTHER_ELEMENTS: ReadonlyArray<readonly [name: string, text: string, reads: string]> = [
  ['a picture', `Before ![Alt text](${PICTURE} "Title") after`, `Before Alt text (${PICTURE}) after`],
  ['a picture without alt text', `![](${PICTURE})`, PICTURE],
  ['a reference-style picture', `![Alt text][pic]\n\n[pic]: ${PICTURE}`, `Alt text (${PICTURE})`],
  ['a picture with two parameters', `![A](${PICTURE}?x=1&copy=2)`, `A (${PICTURE}?x=1&copy=2)`],
  ['a data: picture', '![A](data:image/png;base64,iVBORw0KGgo=)', 'A (data:image/png;base64,iVBORw0KGgo=)'],
  ['a picture in a picture', `![A ![B](${PICTURE}?b)](${PICTURE})`, `A ![B](${PICTURE}?b) (${PICTURE})`],
  ['an <img> element', `Text <img src="${PICTURE}" alt="A &amp; B"> more`, `<img src="${PICTURE}" alt="A &amp; B">`],
  ['an <img> element in a block', `<div><img src='${PICTURE}'></div>`, `<img src='${PICTURE}'>`],
  ['an <img> element in upper case', `<IMG SRC=${PICTURE}>`, `<IMG SRC=${PICTURE}>`],
  ['an <img> element on two lines', `a <img\n  src="${PICTURE}"\n> b`, `src="${PICTURE}"`],
  ['an <img> element that is not closed', `<div>\n<img src="${PICTURE}"`, `<img src="${PICTURE}"`],
  ['an <img> element in two halves', `<im<!-- x -->g src="${PICTURE}">`, '<im'],
  ['srcset', `<img srcset="${PICTURE} 1x, ${PICTURE}?2 2x">`, `srcset="${PICTURE} 1x, ${PICTURE}?2 2x"`],
  ['<picture> and <source>', `<picture><source srcset="${PICTURE}"></picture>`, `<source srcset="${PICTURE}">`],
  ['<svg> with <image>', `<svg><image href="${PICTURE}"/></svg>`, `<svg><image href="${PICTURE}"/></svg>`],
  ['<video> with a poster', `<video poster="${PICTURE}"></video>`, `<video poster="${PICTURE}"></video>`],
  ['<audio>', '<audio src="https://example.com/a.mp3"></audio>', '<audio src="https://example.com/a.mp3">'],
  ['<iframe>', '<iframe src="https://example.com/"></iframe>', '<iframe src="https://example.com/"></iframe>'],
  ['<object>', '<object data="https://example.com/"></object>', '<object data="https://example.com/"></object>'],
  ['<style>', `<style>p{background:url(${PICTURE})}</style>`, `<style>p{background:url(${PICTURE})}</style>`],
  ['an unknown element', '<made-up x="1">Inner **bold**</made-up>', '<made-up x="1">Inner bold</made-up>'],
  ['a picture in the title of a link', `[a](https://example.com/ 'x"><img src="${PICTURE}">')`, 'a'],
];

/** The address of each of these is an ordinary link; the picture in it is text. */
export const PICTURES_IN_A_LINK: ReadonlyArray<readonly [name: string, text: string, reads: string]> = [
  ['a picture', `[![Alt text](${PICTURE})](https://example.com/page)`, `Alt text (${PICTURE})`],
  ['an <img> element', `<a href="https://example.com/page"><img src="${PICTURE}"></a>`, `<img src="${PICTURE}">`],
];

const LOADS = 'img,image,picture,source,video,audio,track,iframe,frame,object,embed,link,script,input,use';
const LOADING_ATTRIBUTES = ['src', 'srcset', 'poster', 'data', 'background', 'xlink:href'];
const CSS_LOAD = /url\(|@import/i;

/** What would request something, among `root` and everything in it. */
export const loadingParts = (root: ParentNode): string[] =>
  [...(root instanceof Element ? [root] : []), ...Array.from(root.querySelectorAll('*'))].flatMap(element => [
    ...(element.matches(LOADS) ? [element.outerHTML] : []),
    // The component library has styles of its own, which load nothing.
    ...(CSS_LOAD.test(element.getAttribute('style') ?? '') ? [`${element.localName}[style]`] : []),
    ...(element.localName === 'style' && CSS_LOAD.test(element.textContent ?? '') ? [element.outerHTML] : []),
    ...LOADING_ATTRIBUTES.filter(name => element.hasAttribute(name)).map(name => `${element.localName}[${name}]`),
  ]);

/**
 * Watch the page while `show` runs. Returns the parts that would request something: nodes that were in the page at any moment,
 * also when they were taken out again, markup that was given to an element of the page, and `new Image()` / `src` by script.
 * A document that markup was only read in counts when it belongs to a window, because then its pictures load.
 */
export function requestsDuring(show: (look: () => void) => void): string[] {
  const found: string[] = [];
  const observer = new MutationObserver(() => undefined);
  const collect = (records: MutationRecord[]): void => {
    for (const { addedNodes, target, type } of records) {
      const nodes = type === 'childList' ? Array.from(addedNodes) : [target];
      for (const node of nodes) if (node instanceof Element) found.push(...loadingParts(node));
    }
  };
  const innerHTML = Object.getOwnPropertyDescriptor(Element.prototype, 'innerHTML')!;
  const src = Object.getOwnPropertyDescriptor(HTMLImageElement.prototype, 'src')!;
  const { Image: PageImage } = window;
  const parse = jest.spyOn(DOMParser.prototype, 'parseFromString');

  Object.defineProperty(Element.prototype, 'innerHTML', {
    ...innerHTML,
    set(this: Element, html: string) {
      if (this.ownerDocument.defaultView) {
        const inert = document.implementation.createHTMLDocument('');
        innerHTML.set!.call(inert.body, html);
        found.push(...loadingParts(inert.body));
      }
      innerHTML.set!.call(this, html);
    },
  });
  Object.defineProperty(HTMLImageElement.prototype, 'src', { ...src, set: value => void found.push(`src = ${value}`) });
  window.Image = class {
    constructor() {
      found.push('new Image()');
    }
  } as unknown as typeof Image;
  observer.observe(document, { childList: true, subtree: true, attributes: true });
  try {
    show(() => collect(observer.takeRecords()));
    collect(observer.takeRecords());
    for (const { value } of parse.mock.results)
      if ((value as Document).defaultView) found.push('a document of a window');
  } finally {
    observer.disconnect();
    parse.mockRestore();
    window.Image = PageImage;
    Object.defineProperty(HTMLImageElement.prototype, 'src', src);
    Object.defineProperty(Element.prototype, 'innerHTML', innerHTML);
  }
  return found;
}
