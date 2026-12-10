/**
 * adaptEmailColoursForDark — dark-mode email colour adaptation (spaarke-mda-darkmode-theme-r3 · task 014).
 *
 * Asserts on output HTML strings and parsed attribute values; jsdom cannot resolve CSS variables, so no computed style.
 * The theme colours are the real `webDarkTheme` tokens.
 */
import { webDarkTheme } from '@fluentui/react-components';
import {
  adaptEmailColoursForDark,
  adaptEmlDocumentForDark,
  parseCssColour,
  type EmailDarkColours,
} from '../adaptEmailColoursForDark';

const THEME: EmailDarkColours = {
  background: webDarkTheme.colorNeutralBackground1,
  foreground: webDarkTheme.colorNeutralForeground1,
  link: webDarkTheme.colorBrandForegroundLink,
};

// --- test-local WCAG helpers (independent of the implementation) -------------------------------------------------

function rgbOf(css: string): [number, number, number] {
  const c = parseCssColour(css);
  if (!c) throw new Error(`cannot parse ${css}`);
  return [c.r, c.g, c.b];
}
function lum([r, g, b]: [number, number, number]): number {
  const f = (v: number) => {
    const s = v / 255;
    return s <= 0.03928 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4);
  };
  return 0.2126 * f(r) + 0.7152 * f(g) + 0.0722 * f(b);
}
function ratio(a: string, b: string): number {
  const [la, lb] = [lum(rgbOf(a)), lum(rgbOf(b))];
  return (Math.max(la, lb) + 0.05) / (Math.min(la, lb) + 0.05);
}
function hue([r, g, b]: [number, number, number]): number {
  const [rn, gn, bn] = [r / 255, g / 255, b / 255];
  const max = Math.max(rn, gn, bn);
  const d = max - Math.min(rn, gn, bn);
  let h: number;
  if (max === rn) h = ((gn - bn) / d) % 6;
  else if (max === gn) h = (bn - rn) / d + 2;
  else h = (rn - gn) / d + 4;
  return (h * 60 + 360) % 360;
}

function dom(html: string): HTMLDivElement {
  const d = document.createElement('div');
  d.innerHTML = html;
  return d;
}
/** The value of one CSS property in an element's inline style, or null. */
function prop(el: Element | null, name: string): string | null {
  const style = el?.getAttribute('style') ?? '';
  for (const piece of style.split(';')) {
    const i = piece.indexOf(':');
    if (i > 0 && piece.slice(0, i).trim().toLowerCase() === name) return piece.slice(i + 1).trim();
  }
  return null;
}
const adapt = (html: string) => adaptEmailColoursForDark(html, THEME);

describe('adaptEmailColoursForDark — text colour', () => {
  it.each([
    ['#000000', 'color:#000000'],
    ['rgb(36,36,36)', 'color:rgb(36,36,36)'],
    ['windowtext', 'color:windowtext'],
    ['rgb(36 36 36) space syntax', 'color:rgb(36 36 36)'],
    ['#333', 'color:#333'],
  ])('removes dark/grey text colour %s so the text inherits the theme foreground', (_label, decl) => {
    const out = dom(adapt(`<p style="${decl}">Hello</p>`));
    expect(out.querySelector('p')?.hasAttribute('style')).toBe(false);
    expect(out.textContent).toBe('Hello');
  });

  it('removes <font color="#333"> (the attribute form)', () => {
    const out = dom(adapt('<font color="#333">Hi</font>'));
    expect(out.querySelector('font')?.hasAttribute('color')).toBe(false);
  });

  it('lightens a dark red to a readable red of the same hue (contrast >= 4.5, hue within 2 degrees)', () => {
    const out = dom(adapt('<p style="color:#ff0000">Hi</p>'));
    const next = prop(out.querySelector('p'), 'color');
    expect(next).not.toBeNull();
    expect(next).not.toBe('#ff0000');
    expect(ratio(next as string, THEME.background)).toBeGreaterThanOrEqual(4.5);
    expect(Math.abs(hue(rgbOf(next as string)) - 0)).toBeLessThanOrEqual(2);
  });

  it('lightens a dark blue font colour and keeps its hue', () => {
    const out = dom(adapt('<font color="#0000ff">Hi</font>'));
    const next = out.querySelector('font')?.getAttribute('color') as string;
    expect(next).toMatch(/^#[0-9a-f]{6}$/);
    expect(ratio(next, THEME.background)).toBeGreaterThanOrEqual(4.5);
    expect(Math.abs(hue(rgbOf(next)) - 240)).toBeLessThanOrEqual(2);
  });

  it.each(['color:#ffffff', 'color:#60cdff', 'color:rgb(96,205,255)', 'color:hsl(200,100%,70%)', 'color:#fff'])(
    'keeps readable text colour (%s) unchanged',
    decl => {
      const html = `<p style="${decl}">Hi</p>`;
      expect(adapt(html)).toBe(html);
    }
  );

  it('keeps !important when it replaces a value', () => {
    const out = dom(adapt('<p style="color:#ff0000 !important">Hi</p>'));
    expect(prop(out.querySelector('p'), 'color')).toMatch(/^#[0-9a-f]{6} !important$/);
  });

  it('parses 4/8-digit hex, hsl and named colours', () => {
    expect(parseCssColour('#f00f')).toEqual({ r: 255, g: 0, b: 0, a: 1 });
    expect(parseCssColour('#ff000080')?.a).toBeCloseTo(0.5, 1);
    expect(parseCssColour('hsl(0 100% 50%)')).toMatchObject({ r: 255, g: 0, b: 0 });
    expect(parseCssColour('rgba(0,0,0,.5)')?.a).toBe(0.5);
    expect(parseCssColour('orange')).toMatchObject({ r: 255, g: 165, b: 0 });
    expect(parseCssColour('windowtext')).toMatchObject({ r: 0, g: 0, b: 0 });
    expect(parseCssColour('grey')).toMatchObject({ r: 128 });
  });
});

describe('adaptEmailColoursForDark — background colour', () => {
  it.each(['background-color:#ffffff', 'background:#f3f3f3', 'background-color:rgb(255,255,255)'])(
    'removes white / light-grey background (%s)',
    decl => {
      const out = dom(adapt(`<div style="${decl}">x</div>`));
      expect(out.querySelector('div')?.hasAttribute('style')).toBe(false);
    }
  );

  it('removes bgcolor="white" and bgcolor="#f3f3f3"', () => {
    const out = dom(adapt('<table bgcolor="white"><tr><td bgcolor="#f3f3f3">x</td></tr></table>'));
    expect(out.querySelector('table')?.hasAttribute('bgcolor')).toBe(false);
    expect(out.querySelector('td')?.hasAttribute('bgcolor')).toBe(false);
  });

  it('darkens a yellow highlight until the dark foreground reads on it (contrast >= 4.5), keeping its hue', () => {
    const out = dom(adapt('<span style="background-color:#ffff00">mark</span>'));
    const next = prop(out.querySelector('span'), 'background-color') as string;
    expect(next).not.toBe('#ffff00');
    expect(ratio(THEME.foreground, next)).toBeGreaterThanOrEqual(4.5);
    expect(Math.abs(hue(rgbOf(next)) - 60)).toBeLessThanOrEqual(2);
  });

  it('keeps a dark background that the theme foreground already reads on', () => {
    const html = '<div style="background-color:#1f1f1f">x</div>';
    expect(adapt(html)).toBe(html);
  });

  it('adapts a plain-colour `background` shorthand but leaves a shorthand with an image alone', () => {
    const plain = dom(adapt('<div style="background:#ffff00">x</div>'));
    expect(prop(plain.querySelector('div'), 'background')).not.toBe('#ffff00');
    const html = '<div style="background:#ffffff no-repeat">x</div>';
    expect(adapt(html)).toBe(html);
  });
});

describe('adaptEmailColoursForDark — everything else is left alone', () => {
  it('keeps non-colour declarations in the same style attribute byte for byte', () => {
    const out = dom(
      adapt(
        '<p style="font-family:Calibri, sans-serif;color:rgb(36,36,36);margin:0 0 4px 0;width:100px;font-size:11pt">x</p>'
      )
    );
    expect(out.querySelector('p')?.getAttribute('style')).toBe(
      'font-family:Calibri, sans-serif;margin:0 0 4px 0;width:100px;font-size:11pt'
    );
  });

  it.each([
    'color:inherit',
    'color:currentColor',
    'color:transparent',
    'color:var(--text)',
    'color:notacolour',
    'color:rgba(0,0,0,0)',
    'background-color:transparent',
    'background-color:inherit',
    'background:linear-gradient(#fff,#000)',
    'background-color:var(--bg)',
  ])('leaves an unparseable or fully transparent colour (%s) unchanged', decl => {
    const html = `<p style="${decl}">x</p>`;
    expect(adapt(html)).toBe(html);
  });

  it('returns equivalent HTML for an input with no colours, and the same string for light mode (no theme)', () => {
    const html = '<div><p>Hello <b>team</b> <a href="https://example.com">link</a></p><ul><li>one</li></ul></div>';
    expect(adapt(html)).toBe(html);
    const withColours = '<p style="color:#000;background:#fff">x</p>';
    expect(adaptEmailColoursForDark(withColours, null)).toBe(withColours);
    expect(adaptEmailColoursForDark(withColours, undefined)).toBe(withColours);
    expect(adaptEmailColoursForDark('', THEME)).toBe('');
  });

  it('handles a whole document and keeps the doctype', () => {
    const out = adapt(
      '<!doctype html><html><head><title>t</title></head><body><p style="color:#000">x</p></body></html>'
    );
    expect(out.startsWith('<!DOCTYPE html>')).toBe(true);
    expect(out).not.toContain('color:#000');
    expect(out).toContain('<title>t</title>');
  });
});

describe('adaptEmailColoursForDark — nothing is added (negative)', () => {
  const FIXTURE =
    '<div style="color:#000;background:#fff;background-image:url(https://t.example/x.png);width:expression(alert(1))" onclick="x()">' +
    '<script>window.__x = 1;</script>' +
    '<img src="https://t.example/p.gif" onerror="window.__y = 1" style="color:#111">' +
    '<font color="#222" face="Arial">t</font>' +
    '<p style="color:#ff0000">r</p></div>';

  function shape(root: Element): string[][] {
    return Array.from(root.querySelectorAll('*')).map(el => [el.tagName, ...el.getAttributeNames().sort()]);
  }
  const count = (s: string, needle: string) => s.split(needle).length - 1;

  it('adds no element, attribute, url() or expression()', () => {
    const before = dom(FIXTURE);
    const out = adapt(FIXTURE);
    const after = dom(out);

    const [b, a] = [shape(before), shape(after)];
    expect(a.map(x => x[0])).toEqual(b.map(x => x[0])); // same elements, same order
    a.forEach((attrs, i) => {
      for (const name of attrs.slice(1)) expect(b[i]).toContain(name); // no attribute the input lacked
    });
    for (const needle of ['url(', 'expression(', 'onerror', 'onclick', '<script', 'https://t.example']) {
      expect(count(out, needle)).toBeLessThanOrEqual(count(FIXTURE, needle));
    }
    // And no declaration that the input lacked, other than a recoloured colour value.
    for (const el of Array.from(after.querySelectorAll('[style]'))) {
      for (const piece of (el.getAttribute('style') ?? '').split(';')) {
        const name = piece.split(':')[0].trim().toLowerCase();
        if (['color', 'background', 'background-color'].includes(name)) continue;
        expect(FIXTURE).toContain(piece.trim());
      }
    }
    expect((window as unknown as Record<string, unknown>).__x).toBeUndefined();
    expect((window as unknown as Record<string, unknown>).__y).toBeUndefined();
  });
});

describe('adaptEmlDocumentForDark — .eml branch', () => {
  const EML =
    '<html><head><title>t</title></head><body><p style="color:rgb(36,36,36)">Hi</p><a href="https://example.com" style="color:#0563c1">l</a></body></html>';

  it('adapts colours and injects the colour-scheme meta and one theme style, nothing else', () => {
    const out = adaptEmlDocumentForDark(EML, THEME);
    const doc = new DOMParser().parseFromString(out, 'text/html');
    expect(doc.querySelector('meta[name="color-scheme"]')?.getAttribute('content')).toBe('dark');
    const styles = doc.querySelectorAll('head style');
    expect(styles).toHaveLength(1);
    expect(styles[0].textContent).toBe(
      `html, body { color: ${THEME.foreground}; background-color: transparent; } a { color: ${THEME.link}; }`
    );
    expect(doc.querySelector('p')?.hasAttribute('style')).toBe(false);
    // The anchor's own inline colour is lightened to a readable blue, not dropped.
    const anchor = prop(doc.querySelector('a'), 'color') as string;
    expect(ratio(anchor, THEME.background)).toBeGreaterThanOrEqual(4.5);
    expect(doc.querySelectorAll('script')).toHaveLength(0);
  });

  it('returns the input unchanged in light mode (no theme)', () => {
    expect(adaptEmlDocumentForDark(EML, null)).toBe(EML);
  });
});
