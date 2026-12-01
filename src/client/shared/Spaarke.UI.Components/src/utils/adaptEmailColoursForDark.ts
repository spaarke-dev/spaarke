/**
 * adaptEmailColoursForDark.ts (spaarke-mda-darkmode-theme-r3 · task 014)
 *
 * Makes an email body readable on a dark surface. A sender's inline colours survive `sanitizeEmailHtml` on purpose (layout
 * depends on them), so an Outlook email's near-black text lands on the dark pane. In dark mode only, this function adjusts
 * the colours that would not read and keeps the ones that do (owner decision 2026-11-30, "Adjust unreadable colours"):
 *
 *   - TEXT colour (`style` `color`, `<font color>`): contrast with the theme background >= 4.5:1 is kept. Otherwise a grey
 *     (HSL saturation < 0.10: black, greys, `windowtext`) is removed so the text inherits the theme foreground, and a hue
 *     keeps its hue and saturation while HSL lightness is raised until contrast reaches 4.5:1 (cap L 0.92, else removed).
 *   - BACKGROUND colour (`background-color`, a plain-colour `background`, `bgcolor`): contrast with the theme foreground
 *     >= 4.5:1 is kept. Otherwise a grey or white (saturation < 0.10) is removed (transparent) and a coloured highlight
 *     keeps hue and saturation while lightness is lowered until the theme foreground reaches 4.5:1 on it.
 *
 * Order matters: this runs BEFORE `sanitizeEmailHtml`, which keeps the last word (`sanitizeEmailHtml(adaptEmailColoursForDark(raw,
 * theme))`). Only the colour declarations / attributes named above are touched; no other property, attribute, element or
 * URL is added, and a colour that cannot be parsed (`inherit`, `currentColor`, `transparent`, gradients, `var()`, unknown
 * names) is left as it is. Parsing uses `DOMParser` / a `template` element (inert: no script runs, no resource loads).
 *
 * With `theme` null/undefined (light mode) the input string is returned untouched, so light output is byte-for-byte
 * what it was before this function existed.
 *
 * React-agnostic pure TS (ADR-022); client-side only (needs `DOMParser` / `document`).
 *
 * @module adaptEmailColoursForDark
 * @see ADR-021 — Fluent v9 design system, dark mode
 */

/** The theme values the function needs. Real values come from the Fluent theme tokens, never from literals (ADR-021). */
export interface EmailDarkColours {
  /** `colorNeutralBackground1` of the dark theme: what the body is drawn on. */
  background: string;
  /** `colorNeutralForeground1` of the dark theme: the inherited text colour. */
  foreground: string;
  /** `colorBrandForegroundLink` of the dark theme: the link colour (used by {@link adaptEmlDocumentForDark}). */
  link: string;
}

/** WCAG 2.x AA contrast for normal text. */
const MIN_CONTRAST = 4.5;
/** Lightness step of the search for a readable lightness. */
const L_STEP = 0.01;
/** Highest lightness a text colour may be raised to. */
const MAX_TEXT_LIGHTNESS = 0.92;
/** Below this HSL saturation a colour is a grey (black, white, greys): it has no hue worth keeping. */
const GREY_SATURATION = 0.1;

// ---------------------------------------------------------------------------
// Colour parsing
// ---------------------------------------------------------------------------

interface Rgba {
  r: number; // 0-255
  g: number;
  b: number;
  a: number; // 0-1
}

/** CSS named colours understood by the parser (the 16 basic names, orange, the gray/grey variants, `windowtext` as black). */
// Partial: an unknown colour name is a miss, so a lookup can return undefined.
const NAMED_COLOURS: Partial<Record<string, [number, number, number]>> = {
  black: [0, 0, 0],
  silver: [192, 192, 192],
  gray: [128, 128, 128],
  grey: [128, 128, 128],
  darkgray: [169, 169, 169],
  darkgrey: [169, 169, 169],
  lightgray: [211, 211, 211],
  lightgrey: [211, 211, 211],
  dimgray: [105, 105, 105],
  dimgrey: [105, 105, 105],
  white: [255, 255, 255],
  maroon: [128, 0, 0],
  red: [255, 0, 0],
  purple: [128, 0, 128],
  fuchsia: [255, 0, 255],
  green: [0, 128, 0],
  lime: [0, 255, 0],
  olive: [128, 128, 0],
  yellow: [255, 255, 0],
  navy: [0, 0, 128],
  blue: [0, 0, 255],
  teal: [0, 128, 128],
  aqua: [0, 255, 255],
  orange: [255, 165, 0],
  windowtext: [0, 0, 0],
};

const clamp = (n: number, lo: number, hi: number): number => Math.min(hi, Math.max(lo, n));

/** One channel of `rgb()`: a number or a percentage. */
function parseChannel(token: string): number | null {
  const m = /^([+-]?(?:\d+\.?\d*|\.\d+))(%?)$/.exec(token);
  if (!m) return null;
  const n = parseFloat(m[1]);
  return clamp(m[2] ? (n / 100) * 255 : n, 0, 255);
}

/** An alpha token: a number (0-1) or a percentage. */
function parseAlpha(token: string | undefined): number | null {
  if (token === undefined) return 1;
  const m = /^([+-]?(?:\d+\.?\d*|\.\d+))(%?)$/.exec(token);
  if (!m) return null;
  const n = parseFloat(m[1]);
  return clamp(m[2] ? n / 100 : n, 0, 1);
}

function hslToRgb(h: number, s: number, l: number): [number, number, number] {
  const hue = ((h % 360) + 360) % 360;
  const c = (1 - Math.abs(2 * l - 1)) * s;
  const x = c * (1 - Math.abs(((hue / 60) % 2) - 1));
  const m = l - c / 2;
  let rgb: [number, number, number];
  if (hue < 60) rgb = [c, x, 0];
  else if (hue < 120) rgb = [x, c, 0];
  else if (hue < 180) rgb = [0, c, x];
  else if (hue < 240) rgb = [0, x, c];
  else if (hue < 300) rgb = [x, 0, c];
  else rgb = [c, 0, x];
  return [(rgb[0] + m) * 255, (rgb[1] + m) * 255, (rgb[2] + m) * 255];
}

/** Splits `rgb(...)` / `hsl(...)` arguments in comma syntax (`1,2,3,0.5`) or space syntax (`1 2 3 / 0.5`). */
function splitArgs(body: string): string[] | null {
  const trimmed = body.trim();
  if (!trimmed) return null;
  const parts = trimmed.includes(',')
    ? trimmed.split(',').map(p => p.trim())
    : trimmed.split(/\s*\/\s*|\s+/).filter(Boolean);
  return parts.length === 3 || parts.length === 4 ? parts : null;
}

/**
 * Parses a plain CSS colour. Returns null for anything else (`inherit`, `currentColor`, `transparent`, gradients, `var()`,
 * unknown names, `!important` must already be stripped by the caller).
 */
export function parseCssColour(value: string): Rgba | null {
  const v = value.trim().toLowerCase();
  if (!v) return null;

  if (v.startsWith('#')) {
    const hex = v.slice(1);
    if (!/^[0-9a-f]+$/.test(hex)) return null;
    if (hex.length === 3 || hex.length === 4) {
      const [r, g, b, a] = hex.split('').map(ch => parseInt(ch + ch, 16));
      return { r, g, b, a: hex.length === 4 ? a / 255 : 1 };
    }
    if (hex.length === 6 || hex.length === 8) {
      return {
        r: parseInt(hex.slice(0, 2), 16),
        g: parseInt(hex.slice(2, 4), 16),
        b: parseInt(hex.slice(4, 6), 16),
        a: hex.length === 8 ? parseInt(hex.slice(6, 8), 16) / 255 : 1,
      };
    }
    return null;
  }

  const fn = /^(rgba?|hsla?)\(([^()]*)\)$/.exec(v);
  if (fn) {
    const args = splitArgs(fn[2]);
    if (!args) return null;
    const a = parseAlpha(args[3]);
    if (a === null) return null;
    if (fn[1].startsWith('rgb')) {
      const [r, g, b] = args.slice(0, 3).map(parseChannel);
      if (r === null || g === null || b === null) return null;
      return { r, g, b, a };
    }
    const hm = /^([+-]?(?:\d+\.?\d*|\.\d+))(?:deg)?$/.exec(args[0]);
    const sm = /^([+-]?(?:\d+\.?\d*|\.\d+))%$/.exec(args[1]);
    const lm = /^([+-]?(?:\d+\.?\d*|\.\d+))%$/.exec(args[2]);
    if (!hm || !sm || !lm) return null;
    const [r, g, b] = hslToRgb(
      parseFloat(hm[1]),
      clamp(parseFloat(sm[1]) / 100, 0, 1),
      clamp(parseFloat(lm[1]) / 100, 0, 1)
    );
    return { r, g, b, a };
  }

  const named = NAMED_COLOURS[v];
  return named ? { r: named[0], g: named[1], b: named[2], a: 1 } : null;
}

// ---------------------------------------------------------------------------
// Colour maths (WCAG 2.x relative luminance, HSL)
// ---------------------------------------------------------------------------

type Rgb = [number, number, number];

function luminance([r, g, b]: Rgb): number {
  const lin = (c: number) => {
    const s = c / 255;
    return s <= 0.03928 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4);
  };
  return 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b);
}

function contrast(a: Rgb, b: Rgb): number {
  const la = luminance(a);
  const lb = luminance(b);
  return (Math.max(la, lb) + 0.05) / (Math.min(la, lb) + 0.05);
}

function rgbToHsl([r, g, b]: Rgb): [number, number, number] {
  const rn = r / 255;
  const gn = g / 255;
  const bn = b / 255;
  const max = Math.max(rn, gn, bn);
  const min = Math.min(rn, gn, bn);
  const l = (max + min) / 2;
  const d = max - min;
  if (d === 0) return [0, 0, l];
  const s = d / (1 - Math.abs(2 * l - 1));
  let h: number;
  if (max === rn) h = ((gn - bn) / d) % 6;
  else if (max === gn) h = (bn - rn) / d + 2;
  else h = (rn - gn) / d + 4;
  return [(h * 60 + 360) % 360, s, l];
}

const toHex = ([r, g, b]: Rgb): string =>
  '#' +
  [r, g, b]
    .map(c =>
      Math.round(clamp(c, 0, 255))
        .toString(16)
        .padStart(2, '0')
    )
    .join('');

/** Blends a colour with alpha over an opaque base, so contrast is judged on what is actually painted. */
function over(c: Rgba, base: Rgb): Rgb {
  return [c.r * c.a + base[0] * (1 - c.a), c.g * c.a + base[1] * (1 - c.a), c.b * c.a + base[2] * (1 - c.a)];
}

/** What to do with one colour value. `keep` leaves the original text alone. */
type Decision = { kind: 'keep' } | { kind: 'remove' } | { kind: 'set'; value: string };

const KEEP: Decision = { kind: 'keep' };
const REMOVE: Decision = { kind: 'remove' };

/** The theme colours, parsed once per call. */
interface ParsedTheme {
  background: Rgb;
  foreground: Rgb;
}

function decideText(raw: string, theme: ParsedTheme): Decision {
  const parsed = parseCssColour(raw);
  if (!parsed || parsed.a === 0) return KEEP; // unparseable or fully transparent: leave alone
  const rgb = over(parsed, theme.background);
  if (contrast(rgb, theme.background) >= MIN_CONTRAST) return KEEP;
  const [h, s, l] = rgbToHsl(rgb);
  if (s < GREY_SATURATION) return REMOVE; // dark/grey text: inherit the theme foreground
  for (let lightness = l + L_STEP; lightness <= MAX_TEXT_LIGHTNESS + 1e-9; lightness += L_STEP) {
    const candidate = hslToRgb(h, s, lightness).map(Math.round) as Rgb;
    if (contrast(candidate, theme.background) >= MIN_CONTRAST) return { kind: 'set', value: toHex(candidate) };
  }
  return REMOVE;
}

function decideBackground(raw: string, theme: ParsedTheme): Decision {
  const parsed = parseCssColour(raw);
  if (!parsed || parsed.a === 0) return KEEP;
  const rgb = over(parsed, theme.background);
  if (contrast(rgb, theme.foreground) >= MIN_CONTRAST) return KEEP;
  const [h, s, l] = rgbToHsl(rgb);
  if (s < GREY_SATURATION) return REMOVE; // white / light grey: transparent, the theme background shows
  for (let lightness = l - L_STEP; lightness >= -1e-9; lightness -= L_STEP) {
    const candidate = hslToRgb(h, s, Math.max(0, lightness)).map(Math.round) as Rgb;
    if (contrast(candidate, theme.foreground) >= MIN_CONTRAST) return { kind: 'set', value: toHex(candidate) };
  }
  return REMOVE;
}

// ---------------------------------------------------------------------------
// DOM rewriting
// ---------------------------------------------------------------------------

/** `!important` is carried over to a replaced value. */
const IMPORTANT = /\s*!\s*important\s*$/i;

/**
 * Rewrites the colour declarations of one `style` attribute value. The attribute is split on `;` only to FIND colour
 * declarations; every other piece is returned verbatim, so non-colour text (font, margin, width, `url(...;...)`) is not
 * reformatted. Returns null when nothing changed.
 */
function adaptStyle(style: string, theme: ParsedTheme): string | null {
  let changed = false;
  const out: string[] = [];

  for (const piece of style.split(';')) {
    const m = /^(\s*)([a-z-]+)(\s*:\s*)([\s\S]*?)(\s*)$/i.exec(piece);
    const prop = m ? m[2].toLowerCase() : '';
    if (!m || (prop !== 'color' && prop !== 'background-color' && prop !== 'background')) {
      out.push(piece);
      continue;
    }

    const important = IMPORTANT.exec(m[4]);
    const value = important ? m[4].slice(0, important.index) : m[4];
    const decision = prop === 'color' ? decideText(value, theme) : decideBackground(value, theme);

    if (decision.kind === 'keep') {
      out.push(piece);
    } else if (decision.kind === 'set') {
      changed = true;
      out.push(`${m[1]}${m[2]}${m[3]}${decision.value}${important ? important[0] : ''}${m[5]}`);
    } else {
      changed = true; // removed: drop the piece
    }
  }

  if (!changed) return null;
  const rebuilt = out.filter(p => p.trim() !== '').join(';');
  return rebuilt;
}

/** Adapts every colour in the subtree of `root` (`style`, `color`, `bgcolor`). */
function adaptTree(root: ParentNode, theme: ParsedTheme): void {
  for (const el of Array.from(root.querySelectorAll('[style], [color], [bgcolor]'))) {
    const style = el.getAttribute('style');
    if (style !== null) {
      const next = adaptStyle(style, theme);
      if (next !== null) {
        if (next.trim()) el.setAttribute('style', next);
        else el.removeAttribute('style');
      }
    }

    const colour = el.getAttribute('color');
    if (colour !== null) {
      const d = decideText(colour, theme);
      if (d.kind === 'remove') el.removeAttribute('color');
      else if (d.kind === 'set') el.setAttribute('color', d.value);
    }

    const bg = el.getAttribute('bgcolor');
    if (bg !== null) {
      const d = decideBackground(bg, theme);
      if (d.kind === 'remove') el.removeAttribute('bgcolor');
      else if (d.kind === 'set') el.setAttribute('bgcolor', d.value);
    }
  }
}

function parseTheme(theme: EmailDarkColours): ParsedTheme | null {
  const background = parseCssColour(theme.background);
  const foreground = parseCssColour(theme.foreground);
  if (!background || !foreground) return null;
  return {
    background: [background.r, background.g, background.b],
    foreground: [foreground.r, foreground.g, foreground.b],
  };
}

/** True for input that is a whole document (doctype / html / head / body), which a `template` cannot represent. */
const FULL_DOCUMENT = /<(?:!doctype|html|head|body)[\s>]/i;

/**
 * Adapts the colours of an email-body HTML string for the dark theme. Returns `html` unchanged when `theme` is
 * null/undefined (light mode), when `html` is empty, or when the theme colours cannot be parsed.
 *
 * Run `sanitizeEmailHtml` on the result: `sanitizeEmailHtml(adaptEmailColoursForDark(raw, theme))`.
 */
export function adaptEmailColoursForDark(html: string, theme: EmailDarkColours | null | undefined): string {
  if (!html || !theme) return html;
  const parsedTheme = parseTheme(theme);
  if (!parsedTheme) return html;

  if (FULL_DOCUMENT.test(html)) {
    const doc = new DOMParser().parseFromString(html, 'text/html');
    adaptTree(doc, parsedTheme);
    return serialiseDocument(doc, html);
  }

  const template = document.createElement('template');
  template.innerHTML = html;
  adaptTree(template.content, parsedTheme);
  return template.innerHTML;
}

function serialiseDocument(doc: Document, original: string): string {
  const doctype = /^\s*<!doctype/i.test(original) ? '<!DOCTYPE html>' : '';
  return doctype + doc.documentElement.outerHTML;
}

/**
 * The `.eml` branch: adapts the server-rendered HTML document and injects into its head one
 * `<meta name="color-scheme" content="dark">` and one `<style>` that sets the theme foreground / a transparent background
 * on `html, body` and the theme link colour on `a` (an anchor with its own inline colour keeps it: inline wins). The
 * style holds nothing else. Returns `html` unchanged when `theme` is null/undefined (light mode).
 *
 * The result is meant for a `sandbox=""` iframe `srcDoc` (no scripts, no same-origin), which stays as it is.
 */
export function adaptEmlDocumentForDark(html: string, theme: EmailDarkColours | null | undefined): string {
  if (!html || !theme) return html;
  const parsedTheme = parseTheme(theme);
  if (!parsedTheme) return html;

  const doc = new DOMParser().parseFromString(html, 'text/html');
  adaptTree(doc, parsedTheme);

  const meta = doc.createElement('meta');
  meta.setAttribute('name', 'color-scheme');
  meta.setAttribute('content', 'dark');
  const style = doc.createElement('style');
  style.textContent = `html, body { color: ${theme.foreground}; background-color: transparent; } a { color: ${theme.link}; }`;
  doc.head.appendChild(meta);
  doc.head.appendChild(style);

  return serialiseDocument(doc, html);
}
