/**
 * Guard: the theme rules of spaarke-mda-darkmode-theme-r3 stay true (task 050, FR-24, Success Criteria 7 and 8).
 *
 * Why. Phases 1-3 of the project removed the OS theme read (`prefers-color-scheme`), the wrong storage key
 * (`spaarke_theme`), the per-surface detectors, the one-line step headers (#3358), the hand-rolled scrollbars, the hex
 * colours and the Auto choice. Without a build check each of them comes back with the next copied file, so this scan fails
 * the build when one does. Rule text: `.claude/constraints/theme-consistency.md`; project spec FR-24.
 *
 * What it checks. Nine rules, each with its scan roots. "src" is the repository's `src/` folder; "UIC" is
 * `src/client/shared/Spaarke.UI.Components/src`. Rule ids are stable: the rule documents cite them.
 *   1. `prefers-color-scheme`   - the text `prefers-color-scheme` in code (.ts .tsx .js .mjs .html .css) under src, outside
 *                                 `src/client/office-addins/**` (Office owns its own theming). Comments are ignored; a string
 *                                 or a CSS `@media` is not. `forced-colors` and `-ms-high-contrast` queries never match.
 *   2. `spaarke_theme-key`      - the key `spaarke_theme` anywhere under src (code, json, xml, md, ps1, py, cs). The one key is
 *                                 `spaarke-theme` (`THEME_STORAGE_KEY`). Comments in code files are ignored.
 *   3. `local-theme-detector`   - a declaration named `getEffectiveDarkMode` or `getUserThemePreference` (function, const/let/var,
 *                                 `export { x as name }`, class or object method) anywhere under src except
 *                                 `UIC/utils/themeStorage.ts`. Calls, imports and plain re-exports are not declarations.
 *   4. `wizard-hide-title`      - a JSX `<WizardShell` or `<InvoiceSubmissionWizard` element that carries an `embedded`
 *                                 attribute but no `hideTitle` attribute, in .tsx/.jsx under `src/solutions/**` or
 *                                 `UIC/components/**` (ADR-050: embedded under platform chrome, the host owns the title). A modal
 *                                 wizard (no `embedded`) draws its own dialog title and is not reported.
 *   5. `thin-scrollbar`         - a `makeStyles` slot under UIC that sets `overflow`, `overflowX` or `overflowY` to a value with
 *                                 `auto` or `scroll` and has no `...thinScrollbarStyle` or `...thinScrollbarDescendantStyle`
 *                                 spread in the same slot. Inline `style={{}}` objects are not slots.
 *   6. `step-subtitle-style`    - a `stepSubtitle: {` style key in .ts/.tsx under src, outside `UIC/components/Wizard/WizardStepHeader.tsx`.
 *   7. `hex-colour`             - a hex colour literal (`#rgb`, `#rgba`, `#rrggbb`, `#rrggbbaa`) inside a string or template in
 *                                 .ts/.tsx/.css under UIC. Colours come from Fluent tokens (ADR-021).
 *   8. `auto-theme-value`       - an `'auto'` theme value in .ts/.tsx/.js/.mjs under UIC, `src/client/webresources/js/**` and
 *                                 `src/solutions/**`: in a union or list with `'light'`/`'dark'`, compared with or assigned to
 *                                 a theme/preference/colour-scheme name, passed to a theme function, stored under a theme key,
 *                                 or a `case 'auto'` in a file that handles themes. `overflow: 'auto'` and the like never match.
 *   9. `pcf-color-scheme`       - a `FluentProvider` (JSX element or `React.createElement(FluentProvider, {...})`) in .ts/.tsx
 *                                 under `src/client/pcf/**` (outside `stories/` and `.storybook/`) whose props have no
 *                                 `className` from `getColorSchemeClassName(...)` or a `colorSchemeClassName`, or set
 *                                 `colorScheme` inline. A PCF does not own the page root, and Fluent copies the provider's class
 *                                 names (not its style) to the dialogs and menus it portals to `<body>` (FR-06; task 046 D-046-1).
 *
 * What it skips (all rules). `node_modules`, `dist`, `out`, `build`, `bin`, `obj`, `coverage` and other build-output folders;
 * `__tests__` and `__mocks__` folders; `*.test.*` and `*.spec.*` files; `jest.setup.*` and `jest.config.*` files (test setup, not
 * shipped); this guard itself (it sits in `__tests__`). Generated output is skipped too: a file named `bundle.js` (a built control
 * copied into a solution) and any file with a line longer than 20,000 characters (a code page built into one html file, a bundled
 * script). The source of each is scanned where it lives. Any further skip is a named entry in NAMED_EXCLUSIONS with its reason.
 * Not scanned at all: a `.py` file for rule 1 (not in its extension list; `src/accelerators/.../review_visuals.py` writes the
 * `prefers-color-scheme` rule of a standalone HTML report and is outside the project's scope).
 *
 * Intentional high-contrast code is not a violation (regression inventory C18): `forced-colors` and `-ms-high-contrast` media
 * queries and the `teamsHighContrastTheme` selection have a must-not-fire control.
 *
 * Ratchet. `scripts/quality/theme-guards.baseline.txt` lists the violations that exist today, one line each:
 * `rule|repo-relative path|reason`. A violation that is not listed fails and names the rule and file; a listed entry that no longer
 * violates fails until it is removed; a line without a reason fails; more than 25 entries for one rule fails (the owning fix task
 * missed scope). The ratchet is per rule and file: a second violation of the same rule in a listed file is not seen.
 *
 * Fix a violation by using the shared theme module (`@spaarke/ui-components` themeStorage / `usePcfTheme` / `useTheme`),
 * `WizardStepHeader`, `thinScrollbarStyle`, Fluent tokens and `hideTitle={embedded}`. Do not add a baseline entry for code
 * written under spaarke-mda-darkmode-theme-r3 or later; an entry needs a reason a reviewer can check.
 *
 * Controls. Each rule has must-fire fixtures (a source the rule reports) and must-not-fire fixtures (a near miss it ignores); a
 * count assertion per rule fails the suite when a control is deleted.
 *
 * Enforced by: this test (UIC jest suite, run by .github/workflows/client-tests.yml).
 */
import * as fs from 'fs';
import * as path from 'path';

export type ThemeGuardRule =
  | 'prefers-color-scheme'
  | 'spaarke_theme-key'
  | 'local-theme-detector'
  | 'wizard-hide-title'
  | 'thin-scrollbar'
  | 'step-subtitle-style'
  | 'hex-colour'
  | 'auto-theme-value'
  | 'pcf-color-scheme';

export const RULE_IDS: readonly ThemeGuardRule[] = [
  'prefers-color-scheme',
  'spaarke_theme-key',
  'local-theme-detector',
  'wizard-hide-title',
  'thin-scrollbar',
  'step-subtitle-style',
  'hex-colour',
  'auto-theme-value',
  'pcf-color-scheme',
];

export interface ISourceFile {
  /** Path relative to the repository root, forward slashes (e.g. `src/solutions/X/src/App.tsx`). */
  file: string;
  source: string;
}

export interface IViolation {
  rule: ThemeGuardRule;
  file: string;
}

export interface IBaselineEntry extends IViolation {
  reason: string;
}

/** A path that a rule does not scan, with the reason a reviewer can check. */
export interface INamedExclusion extends IViolation {
  reason: string;
}

/**
 * Paths a rule does not scan, each with the reason a reviewer can check; each must still excuse a real violation (a stale entry
 * fails). Empty today: `adaptEmailColoursForDark.ts` (a CSS named-colour table: colour words, not hex) does not trip rule 7, and
 * `src/accelerators/` (a Python-generated report) is not an extension rule 1 scans.
 */
const NAMED_EXCLUSIONS: readonly INamedExclusion[] = [];

const UIC = 'src/client/shared/Spaarke.UI.Components/src';
const THEME_STORAGE_FILE = `${UIC}/utils/themeStorage.ts`;
const WIZARD_STEP_HEADER_FILE = `${UIC}/components/Wizard/WizardStepHeader.tsx`;
const OFFICE_ADDINS = /^src\/client\/office-addins\//;

/**
 * Escalation threshold of task 050: more than 25 baseline entries for one rule means the owning fix task likely missed scope.
 * `thin-scrollbar` is capped at 0: its baseline was worked down to empty (#3455), so a scroll slot without the shared style
 * fails the build and cannot be listed instead.
 */
const BASELINE_CAP_DEFAULT = 25;
const BASELINE_CAP: Readonly<Partial<Record<ThemeGuardRule, number>>> = { 'thin-scrollbar': 0 };

// ---------------------------------------------------------------------------------------------------------------------
// Comment- and string-aware walk (copied from wizardLookupPatternGuard.test.ts, with a view switch).
// ---------------------------------------------------------------------------------------------------------------------

/**
 * `noComments` keeps string text and drops comments; `code` drops comments and blanks the text of strings (quotes kept);
 * `strings` blanks everything except the text of strings and template literals. All three views of one source have the same
 * length per line, so an index found in one is valid in another.
 */
export type SourceView = 'noComments' | 'code' | 'strings';

const blankOf = (text: string): string => text.replace(/[^\n]/g, ' ');

/**
 * Known limits (a source scan, not a parser): a regular-expression literal that contains a quote or `//`, and an apostrophe in
 * JSX text, can open a bogus string; a quote string ends at the line end, so the damage stops at that line.
 */
function walk(
  source: string,
  start: number,
  view: SourceView,
  untilCloseBrace: boolean
): { text: string; end: number } {
  const out: string[] = [];
  let i = start;
  let depth = 0;
  const n = source.length;
  const stringText = (text: string): string => (view === 'code' ? blankOf(text) : text);
  while (i < n) {
    const c = source[i];
    const d = source[i + 1];
    if (c === '/' && d === '/') {
      while (i < n && source[i] !== '\n') i++;
    } else if (c === '/' && d === '*') {
      const close = source.indexOf('*/', i + 2);
      const stop = close === -1 ? n : close + 2;
      out.push(blankOf(source.slice(i, stop)));
      i = stop;
    } else if (c === '"' || c === "'") {
      let j = i + 1;
      while (j < n && source[j] !== c && source[j] !== '\n') j += source[j] === '\\' ? 2 : 1;
      const closed = j < n && source[j] === c;
      out.push(c + stringText(source.slice(i + 1, Math.min(j, n))) + (closed ? c : ''));
      i = closed ? j + 1 : Math.min(j, n);
    } else if (c === '`') {
      out.push(c);
      i++;
      while (i < n && source[i] !== '`') {
        if (source[i] === '\\') {
          out.push(stringText(source.slice(i, i + 2)));
          i += 2;
        } else if (source[i] === '$' && source[i + 1] === '{') {
          const inner = walk(source, i + 2, view, true);
          out.push(view === 'strings' ? '  ' : '${', inner.text, view === 'strings' ? ' ' : '}');
          i = inner.end;
        } else {
          out.push(stringText(source[i]));
          i++;
        }
      }
      if (i < n) {
        out.push('`');
        i++;
      }
    } else {
      if (untilCloseBrace && c === '}' && depth === 0) return { text: out.join(''), end: i + 1 };
      if (c === '{') depth++;
      else if (c === '}') depth--;
      out.push(view === 'strings' && c !== '\n' ? ' ' : c);
      i++;
    }
  }
  return { text: out.join(''), end: n };
}

export function viewOf(source: string, view: SourceView): string {
  return walk(source, 0, view, false).text;
}

/** Comments removed; string text kept. */
export const stripComments = (source: string): string => viewOf(source, 'noComments');
/** Comments removed and string text blanked: only code remains. */
export const codeOnly = (source: string): string => viewOf(source, 'code');
/** Only the text of strings and template literals remains. */
export const stringsOnly = (source: string): string => viewOf(source, 'strings');

/** CSS comments only (a `//` in CSS is not a comment, and `url(http://...)` must survive). */
const stripCssComments = (source: string): string => source.replace(/\/\*[\s\S]*?\*\//g, m => blankOf(m));

/** HTML: html comments, then the JS/CSS comment walk (a script or style block is code). */
const stripHtmlComments = (source: string): string =>
  stripComments(source.replace(/<!--[\s\S]*?-->/g, m => blankOf(m)));

const ext = (file: string): string => path.extname(file).toLowerCase();

/** Comments removed in the way that suits the file type; other text files are returned as they are. */
function withoutComments(f: ISourceFile): string {
  switch (ext(f.file)) {
    case '.ts':
    case '.tsx':
    case '.js':
    case '.mjs':
    case '.jsx':
      return stripComments(f.source);
    case '.css':
      return stripCssComments(f.source);
    case '.html':
      return stripHtmlComments(f.source);
    default:
      return f.source;
  }
}

/** Index of the `}` that closes the `{` at `open` in a `code` view (strings are blank there, so braces are real). */
function matchBrace(code: string, open: number): number {
  let depth = 0;
  for (let i = open; i < code.length; i++) {
    if (code[i] === '{') depth++;
    else if (code[i] === '}') {
      depth--;
      if (depth === 0) return i;
    }
  }
  return -1;
}

const NOT_IDENT_BEFORE = '(?<![A-Za-z0-9_$])';
const NOT_IDENT_AFTER = '(?![A-Za-z0-9_$])';

// ---------------------------------------------------------------------------------------------------------------------
// Scan scope helpers.
// ---------------------------------------------------------------------------------------------------------------------

const CODE_EXT = /\.(ts|tsx|js|mjs|html|css)$/;
const TS_EXT = /\.(ts|tsx)$/;
const JS_FAMILY_EXT = /\.(ts|tsx|js|mjs)$/;
const JSX_EXT = /\.(tsx|jsx)$/;

const inUic = (file: string): boolean => file.startsWith(`${UIC}/`);

// ---------------------------------------------------------------------------------------------------------------------
// Rule 1: prefers-color-scheme
// ---------------------------------------------------------------------------------------------------------------------

export function hasPrefersColorScheme(f: ISourceFile): boolean {
  if (!CODE_EXT.test(f.file) || !f.file.startsWith('src/') || OFFICE_ADDINS.test(f.file)) return false;
  if (!f.source.includes('prefers-color-scheme')) return false;
  return withoutComments(f).includes('prefers-color-scheme');
}

// ---------------------------------------------------------------------------------------------------------------------
// Rule 2: spaarke_theme
// ---------------------------------------------------------------------------------------------------------------------

const TEXT_EXT = /\.(ts|tsx|js|mjs|jsx|html|css|json|xml|md|ps1|py|cs)$/;
const WRONG_KEY = new RegExp(String.raw`${NOT_IDENT_BEFORE}spaarke_theme${NOT_IDENT_AFTER}`);

export function hasWrongThemeKey(f: ISourceFile): boolean {
  if (!TEXT_EXT.test(f.file) || !f.file.startsWith('src/')) return false;
  if (!f.source.includes('spaarke_theme')) return false;
  return WRONG_KEY.test(withoutComments(f));
}

// ---------------------------------------------------------------------------------------------------------------------
// Rule 3: a local getEffectiveDarkMode / getUserThemePreference
// ---------------------------------------------------------------------------------------------------------------------

const DETECTOR = '(?:getEffectiveDarkMode|getUserThemePreference)';
const DETECTOR_DECLARATIONS: readonly RegExp[] = [
  // function getEffectiveDarkMode(...), export function, export default function, async function
  new RegExp(String.raw`${NOT_IDENT_BEFORE}function\s*\*?\s*${DETECTOR}${NOT_IDENT_AFTER}`),
  // const|let|var getEffectiveDarkMode = ...
  new RegExp(String.raw`${NOT_IDENT_BEFORE}(?:const|let|var)\s+${DETECTOR}${NOT_IDENT_AFTER}`),
  // export { x as getEffectiveDarkMode } (with or without `from`): a second public name
  new RegExp(String.raw`export\s*(?:type\s*)?\{[^}]*${NOT_IDENT_BEFORE}as\s+${DETECTOR}${NOT_IDENT_AFTER}[^}]*\}`),
  // class or object method at the start of a line: getEffectiveDarkMode(context) { ... }
  new RegExp(
    String.raw`^[ \t]*(?:(?:public|private|protected|static|async|readonly)\s+)*${DETECTOR}\s*(?:<[^>\n]*>)?\s*\([^)]*\)\s*(?::\s*[^{=;\n]+)?\{`,
    'm'
  ),
];

export function declaresLocalThemeDetector(f: ISourceFile): boolean {
  if (!JS_FAMILY_EXT.test(f.file) || !f.file.startsWith('src/') || f.file === THEME_STORAGE_FILE) return false;
  if (!/getEffectiveDarkMode|getUserThemePreference/.test(f.source)) return false;
  const code = codeOnly(f.source);
  return DETECTOR_DECLARATIONS.some(re => re.test(code));
}

// ---------------------------------------------------------------------------------------------------------------------
// Rule 4: WizardShell / InvoiceSubmissionWizard without hideTitle
// ---------------------------------------------------------------------------------------------------------------------

const HIDE_TITLE_ELEMENT = new RegExp(String.raw`<(WizardShell|InvoiceSubmissionWizard)(?![A-Za-z0-9_$.\-])`, 'g');
const HIDE_TITLE_ATTRIBUTE = new RegExp(String.raw`${NOT_IDENT_BEFORE}hideTitle${NOT_IDENT_AFTER}`);
const EMBEDDED_ATTRIBUTE = new RegExp(String.raw`${NOT_IDENT_BEFORE}embedded${NOT_IDENT_AFTER}`);

/** Elements (name) of the two wizards whose opening tag has `embedded` but no `hideTitle` attribute. Works on the `code` view. */
function elementsWithoutHideTitle(code: string): string[] {
  const missing: string[] = [];
  for (const m of code.matchAll(HIDE_TITLE_ELEMENT)) {
    const at = m.index ?? 0;
    // `Foo<WizardShell>` is a generic, `x <WizardShell` is JSX: the char before `<` is never an identifier char in JSX.
    if (at > 0 && /[A-Za-z0-9_$]/.test(code[at - 1])) continue;
    let depth = 0;
    let attrs = '';
    let i = at + m[0].length;
    for (; i < code.length; i++) {
      const c = code[i];
      if (c === '{') depth++;
      else if (c === '}') depth--;
      else if (depth === 0 && c === '>') break;
      if (depth === 0) attrs += c;
    }
    if (EMBEDDED_ATTRIBUTE.test(attrs) && !HIDE_TITLE_ATTRIBUTE.test(attrs)) missing.push(m[1]);
  }
  return missing;
}

const WIZARD_SHELL_SCOPE = new RegExp(`^(src/solutions/|${UIC.replace(/\./g, '\\.')}/components/)`);

export function rendersWizardWithoutHideTitle(f: ISourceFile): boolean {
  if (!JSX_EXT.test(f.file) || !WIZARD_SHELL_SCOPE.test(f.file)) return false;
  if (!f.source.includes('<WizardShell') && !f.source.includes('<InvoiceSubmissionWizard')) return false;
  return elementsWithoutHideTitle(codeOnly(f.source)).length > 0;
}

// ---------------------------------------------------------------------------------------------------------------------
// Rule 5: overflow auto|scroll in a makeStyles slot without a thin-scrollbar spread
// ---------------------------------------------------------------------------------------------------------------------

const MAKE_STYLES = new RegExp(String.raw`(?<![A-Za-z0-9_$.])makeStyles\s*\(`, 'g');
const SCROLLING_OVERFLOW = new RegExp(
  String.raw`${NOT_IDENT_BEFORE}['"]?overflow(?:-?[XxYy])?['"]?\s*:\s*['"\`][^'"\`\n]*\b(?:auto|scroll)\b[^'"\`\n]*['"\`]`
);
const THIN_SCROLLBAR_SPREAD = new RegExp(
  String.raw`\.\.\.\s*(?:[A-Za-z0-9_$]+\s*\.\s*)*thinScrollbar(?:Descendant)?Style${NOT_IDENT_AFTER}`
);
/**
 * A slot that hides its scrollbar on purpose (`scrollbarWidth: 'none'`: a chip row, a scroller with its own arrows, an outer
 * scroller whose sections carry their own scrollbars) shows no native scrollbar, so it passes. `scrollbarWidth` set to any
 * other value does not.
 */
const HIDDEN_SCROLLBAR = new RegExp(
  String.raw`${NOT_IDENT_BEFORE}['"]?(?:scrollbarWidth|scrollbar-width)['"]?\s*:\s*['"\`]none['"\`]`
);

/** Number of `makeStyles` slots with a scrolling overflow, no thin-scrollbar spread and no hidden scrollbar. */
function slotsWithoutThinScrollbar(source: string): number {
  const code = codeOnly(source);
  const text = stripComments(source);
  let count = 0;
  for (const m of code.matchAll(MAKE_STYLES)) {
    let open = (m.index ?? 0) + m[0].length;
    while (open < code.length && /\s/.test(code[open])) open++;
    if (code[open] !== '{') continue;
    const close = matchBrace(code, open);
    if (close === -1) continue;
    let depth = 0;
    let slotStart = -1;
    for (let i = open + 1; i < close; i++) {
      if (code[i] === '{') {
        if (depth === 0) slotStart = i;
        depth++;
      } else if (code[i] === '}') {
        depth--;
        if (depth === 0 && slotStart !== -1) {
          const slot = text.slice(slotStart, i + 1);
          if (SCROLLING_OVERFLOW.test(slot) && !THIN_SCROLLBAR_SPREAD.test(slot) && !HIDDEN_SCROLLBAR.test(slot))
            count++;
          slotStart = -1;
        }
      }
    }
  }
  return count;
}

export function hasScrollSlotWithoutThinScrollbar(f: ISourceFile): boolean {
  if (!TS_EXT.test(f.file) || !inUic(f.file)) return false;
  if (!f.source.includes('makeStyles') || !f.source.includes('overflow')) return false;
  return slotsWithoutThinScrollbar(f.source) > 0;
}

// ---------------------------------------------------------------------------------------------------------------------
// Rule 6: a stepSubtitle style key outside WizardStepHeader
// ---------------------------------------------------------------------------------------------------------------------

const STEP_SUBTITLE_KEY = new RegExp(
  String.raw`(?:(?<![A-Za-z0-9_$.'"])stepSubtitle|'stepSubtitle'|"stepSubtitle")\s*:\s*\{`
);

export function hasStepSubtitleStyle(f: ISourceFile): boolean {
  if (!TS_EXT.test(f.file) || !f.file.startsWith('src/') || f.file === WIZARD_STEP_HEADER_FILE) return false;
  if (!f.source.includes('stepSubtitle')) return false;
  return STEP_SUBTITLE_KEY.test(stripComments(f.source));
}

// ---------------------------------------------------------------------------------------------------------------------
// Rule 7: hex colour literal in UIC style code
// ---------------------------------------------------------------------------------------------------------------------

/** `#rgb`, `#rgba`, `#rrggbb`, `#rrggbbaa`: not part of a word, an HTML entity (`&#8217;`) or a `url(#id)` reference. */
const HEX_COLOUR =
  /(?<![A-Za-z0-9_$&])(?<!url\(\s*)#(?:[0-9a-fA-F]{8}|[0-9a-fA-F]{6}|[0-9a-fA-F]{4}|[0-9a-fA-F]{3})(?![A-Za-z0-9_-])/;

export function hasHexColour(f: ISourceFile): boolean {
  if (!/\.(ts|tsx|css)$/.test(f.file) || !inUic(f.file)) return false;
  if (!/#[0-9a-fA-F]{3}/.test(f.source)) return false;
  const text = ext(f.file) === '.css' ? stripCssComments(f.source) : stringsOnly(f.source);
  return HEX_COLOUR.test(text);
}

// ---------------------------------------------------------------------------------------------------------------------
// Rule 8: an 'auto' theme value
// ---------------------------------------------------------------------------------------------------------------------

const Q = String.raw`['"\`]`;
const AUTO = String.raw`${Q}auto${Q}`;
const LIGHT_DARK = String.raw`${Q}(?:light|dark)${Q}`;
const OTHER_MEMBER = String.raw`${Q}[\w-]+${Q}`;
/** A name that carries a theme choice: contains theme, preference or colorScheme (not a bare `mode`). */
const THEME_NAME = String.raw`[A-Za-z0-9_$]*(?:[Tt]heme|THEME|[Pp]reference|PREFERENCE|[Cc]olou?rScheme)[A-Za-z0-9_$]*`;

const AUTO_THEME_PATTERNS: readonly RegExp[] = [
  // 'light' | 'dark' | 'auto'   (a union, in either direction, other members allowed between)
  new RegExp(String.raw`${LIGHT_DARK}(?:\s*\|\s*${OTHER_MEMBER})*\s*\|\s*${AUTO}`),
  new RegExp(String.raw`${AUTO}(?:\s*\|\s*${OTHER_MEMBER})*\s*\|\s*${LIGHT_DARK}`),
  // ['light', 'dark', 'auto']   (a list)
  new RegExp(String.raw`${LIGHT_DARK}(?:\s*,\s*${OTHER_MEMBER})*\s*,\s*${AUTO}`),
  new RegExp(String.raw`${AUTO}(?:\s*,\s*${OTHER_MEMBER})*\s*,\s*${LIGHT_DARK}`),
  // theme === 'auto', themePreference: 'auto', const theme = 'auto'
  new RegExp(String.raw`${NOT_IDENT_BEFORE}${THEME_NAME}\s*(?:[!=]==?|=|:)\s*${AUTO}`),
  // 'auto' === theme
  new RegExp(String.raw`${AUTO}\s*[!=]==?\s*(?:[A-Za-z0-9_$]+\s*\.\s*)*${THEME_NAME}`),
  // setTheme('auto'), storeThemePreference('auto')
  new RegExp(String.raw`${NOT_IDENT_BEFORE}${THEME_NAME}\s*\(\s*${AUTO}`),
  // localStorage.setItem(THEME_STORAGE_KEY, 'auto')
  new RegExp(String.raw`setItem\s*\(\s*[^,()]*(?:[Tt]heme|THEME)[^,()]*,\s*${AUTO}`),
];
const CASE_AUTO = new RegExp(String.raw`${NOT_IDENT_BEFORE}case\s+${AUTO}\s*:`);

export function hasAutoThemeValue(f: ISourceFile): boolean {
  if (!JS_FAMILY_EXT.test(f.file)) return false;
  if (!inUic(f.file) && !f.file.startsWith('src/client/webresources/js/') && !f.file.startsWith('src/solutions/')) {
    return false;
  }
  if (!/['"`]auto['"`]/.test(f.source)) return false;
  const text = stripComments(f.source);
  if (AUTO_THEME_PATTERNS.some(re => re.test(text))) return true;
  return CASE_AUTO.test(text) && /theme/i.test(text);
}

// Rule 9 - pcf-color-scheme.
const PCF_ROOT = 'src/client/pcf/';
const PCF_NOT_SHIPPED = /\/(stories|\.storybook)\//;
const PROVIDER_JSX = /<FluentProvider(?![A-Za-z0-9_$.\-])/g;
const PROVIDER_CREATE = /createElement\(\s*FluentProvider\s*,\s*/g;
const SCHEME_CLASS = new RegExp(
  String.raw`${NOT_IDENT_BEFORE}className\s*[=:]\s*\{?\s*(?:getColorSchemeClassName\s*\(|[A-Za-z0-9_$.]*colorSchemeClassName${NOT_IDENT_AFTER})`
);
const INLINE_SCHEME = new RegExp(String.raw`${NOT_IDENT_BEFORE}colorScheme\s*:`);

/** The props text of each FluentProvider in a `code` view: JSX attributes up to the tag's `>`, or the createElement props object. */
function fluentProviderProps(code: string): string[] {
  const props: string[] = [];
  for (const m of code.matchAll(PROVIDER_JSX)) {
    let depth = 0;
    let end = code.length;
    for (let i = m.index + m[0].length; i < code.length; i++) {
      if (code[i] === '{') depth++;
      else if (code[i] === '}') depth--;
      else if (code[i] === '>' && depth === 0) {
        end = i;
        break;
      }
    }
    props.push(code.slice(m.index, end));
  }
  for (const m of code.matchAll(PROVIDER_CREATE)) {
    const open = m.index + m[0].length;
    // A props value that is not an object literal (a variable, null) cannot be checked: report it.
    props.push(code[open] === '{' ? code.slice(open, matchBrace(code, open) + 1) : '');
  }
  return props;
}

export function hasPcfProviderWithoutColorSchemeClass(f: ISourceFile): boolean {
  if (!f.file.startsWith(PCF_ROOT) || !TS_EXT.test(f.file) || PCF_NOT_SHIPPED.test(f.file)) return false;
  if (!f.source.includes('FluentProvider')) return false;
  return fluentProviderProps(viewOf(f.source, 'code')).some(p => INLINE_SCHEME.test(p) || !SCHEME_CLASS.test(p));
}

// ---------------------------------------------------------------------------------------------------------------------
// The rules, the scan, the ratchet.
// ---------------------------------------------------------------------------------------------------------------------

export const RULES: Readonly<Record<ThemeGuardRule, (f: ISourceFile) => boolean>> = {
  'prefers-color-scheme': hasPrefersColorScheme,
  'spaarke_theme-key': hasWrongThemeKey,
  'local-theme-detector': declaresLocalThemeDetector,
  'wizard-hide-title': rendersWizardWithoutHideTitle,
  'thin-scrollbar': hasScrollSlotWithoutThinScrollbar,
  'step-subtitle-style': hasStepSubtitleStyle,
  'hex-colour': hasHexColour,
  'auto-theme-value': hasAutoThemeValue,
  'pcf-color-scheme': hasPcfProviderWithoutColorSchemeClass,
};

/** Every violation, sorted for a stable report. Named exclusions are NOT applied here (see `applyExclusions`). */
export function findRawViolations(files: readonly ISourceFile[]): IViolation[] {
  const found: IViolation[] = [];
  for (const f of files) {
    for (const rule of RULE_IDS) {
      if (RULES[rule](f)) found.push({ rule, file: f.file });
    }
  }
  return found.sort((a, b) => (a.rule + a.file).localeCompare(b.rule + b.file));
}

const key = (v: IViolation): string => `${v.rule} ${v.file}`;

/** Violations that survive the named exclusions, and the exclusions that excuse nothing (stale). */
export function applyExclusions(
  violations: readonly IViolation[],
  exclusions: readonly IViolation[]
): { remaining: IViolation[]; staleExclusions: string[] } {
  const excluded = new Set(exclusions.map(key));
  const current = new Set(violations.map(key));
  return {
    remaining: violations.filter(v => !excluded.has(key(v))),
    staleExclusions: exclusions.map(key).filter(k => !current.has(k)),
  };
}

/** The ratchet: violations not in the baseline, and baseline entries that no longer violate. */
export function applyBaseline(
  violations: readonly IViolation[],
  baseline: readonly IViolation[]
): { unlisted: string[]; stale: string[] } {
  const current = new Set(violations.map(key));
  const listed = new Set(baseline.map(key));
  return {
    unlisted: violations.map(key).filter(k => !listed.has(k)),
    stale: baseline.map(key).filter(k => !current.has(k)),
  };
}

/** `rule|path|reason` lines; blank lines and `#` comments skipped. Malformed lines are returned so a test can fail on them. */
export function parseBaseline(text: string): { entries: IBaselineEntry[]; malformed: string[] } {
  const entries: IBaselineEntry[] = [];
  const malformed: string[] = [];
  for (const raw of text.split(/\r?\n/)) {
    const line = raw.trim();
    if (line === '' || line.startsWith('#')) continue;
    const [rule, file, ...reason] = line.split('|');
    if (!RULE_IDS.includes(rule as ThemeGuardRule) || !file || reason.join('|').trim().length < 10) {
      malformed.push(line);
      continue;
    }
    entries.push({ rule: rule as ThemeGuardRule, file: file.trim(), reason: reason.join('|').trim() });
  }
  return { entries, malformed };
}

// ---------------------------------------------------------------------------------------------------------------------
// The repository walk.
// ---------------------------------------------------------------------------------------------------------------------

const SKIP_DIRECTORIES = new Set([
  'node_modules',
  'dist',
  'out',
  'build',
  'bin',
  'obj',
  'coverage',
  '.git',
  '.vite',
  '.turbo',
  '__tests__',
  '__mocks__',
]);
const TEST_FILE = /\.(test|spec)\.[A-Za-z]+$/;
const TEST_SETUP_FILE = /^jest\.(setup|config)\./;
const MINIFIED_LINE = 20000;

/** Generated output: a built control copy, or a file with a line so long it can only be minified. */
export function isGeneratedOutput(file: string, source: string): boolean {
  if (path.basename(file) === 'bundle.js') return true;
  if (source.length < MINIFIED_LINE) return false;
  let from = 0;
  while (from < source.length) {
    let to = source.indexOf('\n', from);
    if (to === -1) to = source.length;
    if (to - from > MINIFIED_LINE) return true;
    from = to + 1;
  }
  return false;
}

/** True when the walk reads the file at all (type, test, setup); generated output is decided after the read. */
export function isScannedPath(file: string): boolean {
  const base = path.basename(file);
  return TEXT_EXT.test(base) && !TEST_FILE.test(base) && !TEST_SETUP_FILE.test(base);
}

function collectSources(repoRoot: string): ISourceFile[] {
  const found: ISourceFile[] = [];
  const walkDir = (dir: string): void => {
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
      const full = path.join(dir, entry.name);
      if (entry.isDirectory()) {
        if (!SKIP_DIRECTORIES.has(entry.name)) walkDir(full);
      } else if (isScannedPath(entry.name)) {
        const file = path.relative(repoRoot, full).split(path.sep).join('/');
        const source = fs.readFileSync(full, 'utf-8');
        if (!isGeneratedOutput(file, source)) found.push({ file, source });
      }
    }
  };
  walkDir(path.join(repoRoot, 'src'));
  return found;
}

// src/client/shared/Spaarke.UI.Components/src/__tests__ -> repository root
const REPO_ROOT = path.resolve(__dirname, '../../../../../..');
const BASELINE_FILE = path.join(REPO_ROOT, 'scripts', 'quality', 'theme-guards.baseline.txt');

describe('theme guards - repository', () => {
  const files = collectSources(REPO_ROOT);
  const raw = findRawViolations(files);
  const { remaining, staleExclusions } = applyExclusions(raw, NAMED_EXCLUSIONS);
  const { entries: baseline, malformed } = parseBaseline(fs.readFileSync(BASELINE_FILE, 'utf-8'));
  const { unlisted, stale } = applyBaseline(remaining, baseline);

  it('scans the tree (sanity: the scan is not empty and reaches the known theme files)', () => {
    const scanned = new Set(files.map(f => f.file));
    expect(files.length).toBeGreaterThan(1500);
    expect(scanned).toContain(THEME_STORAGE_FILE);
    expect(scanned).toContain('src/client/webresources/js/sprk_ThemeMenu.js');
    expect(scanned).toContain(`${UIC}/components/CreateRecordWizard/CreateRecordWizard.tsx`);
    expect(scanned).toContain('src/client/office-addins/outlook/taskpane/index.tsx');
  });

  it('skips build output and test files (sanity)', () => {
    const scanned = files.map(f => f.file);
    expect(scanned.filter(f => /(^|\/)(node_modules|dist|out|__tests__)\//.test(f))).toEqual([]);
    expect(scanned.filter(f => path.basename(f) === 'bundle.js')).toEqual([]);
    expect(scanned.filter(f => TEST_FILE.test(path.basename(f)))).toEqual([]);
  });

  it('no file breaks a theme rule that is not in the baseline (rule and file are named)', () => {
    expect(unlisted).toEqual([]);
  });

  it('every baseline entry still violates (remove an entry once it is fixed)', () => {
    expect(stale).toEqual([]);
  });

  it('every named exclusion still excuses a violation (remove an exclusion once it is not needed)', () => {
    expect(staleExclusions).toEqual([]);
  });

  it('every baseline line is `rule|path|reason` with a rule id and a reason', () => {
    expect(malformed).toEqual([]);
  });

  it('every named exclusion carries a reason', () => {
    expect(NAMED_EXCLUSIONS.filter(e => e.reason.trim().length < 10)).toEqual([]);
  });

  it(`no rule has more than ${BASELINE_CAP_DEFAULT} baseline entries unless its cap is raised above (the owning fix task missed scope)`, () => {
    for (const rule of RULE_IDS) {
      const count = baseline.filter(b => b.rule === rule).length;
      expect({ rule, count, withinCap: count <= (BASELINE_CAP[rule] ?? BASELINE_CAP_DEFAULT) }).toEqual({
        rule,
        count,
        withinCap: true,
      });
    }
  });
});

// ---------------------------------------------------------------------------------------------------------------------
// Controls: each rule can fire, and can stay quiet.
// ---------------------------------------------------------------------------------------------------------------------

interface IFixture {
  label: string;
  file: string;
  source: string;
}

const WIZ = `${UIC}/components/CreateSeededWizard/SeededStep.tsx`;
const UIC_STYLE = `${UIC}/components/Seeded/Seeded.tsx`;
const PAGE = 'src/solutions/SeededPage/src/App.tsx';
const PCF = 'src/client/pcf/SeededControl/control/index.ts';
const PCF_HOST = 'src/client/pcf/SeededControl/control/SeededHost.tsx';
const WEB_RESOURCE = 'src/client/webresources/js/sprk_seeded.js';

const fx = (label: string, file: string, source: string): IFixture => ({ label, file, source });

const MUST_FIRE: Readonly<Record<ThemeGuardRule, readonly IFixture[]>> = {
  'prefers-color-scheme': [
    fx('a matchMedia query in a PCF', PCF, "const q = window.matchMedia('(prefers-color-scheme: dark)');"),
    fx(
      'a CSS media query',
      'src/solutions/Seeded/styles.css',
      '@media (prefers-color-scheme: dark) { :root { color: #fff; } }'
    ),
    fx(
      'an html style block',
      'src/solutions/Seeded/dialog.html',
      '<style>@media (prefers-color-scheme: dark) { body { } }</style>'
    ),
    fx('a web resource script', WEB_RESOURCE, 'var m = window.matchMedia("(prefers-color-scheme: dark)");'),
    fx('a module script', 'src/solutions/Seeded/tools/theme.mjs', "export const q = '(prefers-color-scheme: light)';"),
    fx(
      'code after a comment on the same line',
      PCF,
      "/* os */ const q = matchMedia('(prefers-color-scheme: dark)'); // read"
    ),
  ],
  'spaarke_theme-key': [
    fx('a localStorage read', PAGE, "const v = localStorage.getItem('spaarke_theme');"),
    fx('a double-quoted write in a web resource', WEB_RESOURCE, 'localStorage.setItem("spaarke_theme", "dark");'),
    fx('a constant', PCF, "export const KEY = 'spaarke_theme';"),
    fx('a template literal', PAGE, 'const k = `spaarke_theme`;'),
    fx('a json file', 'src/solutions/Seeded/config.json', '{ "themeKey": "spaarke_theme" }'),
    fx('a script that is not a code file', 'src/solutions/Seeded/deploy.ps1', "$key = 'spaarke_theme'"),
  ],
  'local-theme-detector': [
    fx('a function declaration', PCF, 'export function getEffectiveDarkMode(context) { return false; }'),
    fx('a getUserThemePreference function', PAGE, 'function getUserThemePreference() { return "dark"; }'),
    fx('a const arrow', PAGE, 'export const getEffectiveDarkMode = () => false;'),
    fx('a let', PAGE, "let getUserThemePreference = () => 'light';"),
    fx('an alias export', PCF, "export { sharedGetEffectiveDarkMode as getEffectiveDarkMode } from './shared';"),
    fx(
      'a class method',
      PCF,
      'class T {\n  public getEffectiveDarkMode(context?: Ctx): boolean {\n    return false;\n  }\n}'
    ),
    fx('an async function default export', PCF, 'export default async function getUserThemePreference() {}'),
  ],
  'wizard-hide-title': [
    fx(
      'an embedded WizardShell with no hideTitle',
      PAGE,
      'const a = <WizardShell embedded title="x" onClose={close} />;'
    ),
    fx(
      'a multi-line WizardShell with children',
      WIZ,
      'return (\n  <WizardShell\n    embedded={embedded}\n    title="Create"\n    steps={steps}\n    onClose={() => close()}\n  >\n    {children}\n  </WizardShell>\n);'
    ),
    fx(
      'an embedded InvoiceSubmissionWizard with no hideTitle',
      WIZ,
      'const a = <InvoiceSubmissionWizard embedded matterId={id} />;'
    ),
    fx('a spread alone does not prove hideTitle', PAGE, 'const a = <WizardShell embedded {...rest} />;'),
    fx(
      'hideTitle on a sibling element only',
      PAGE,
      'const a = (<><Other hideTitle /><WizardShell embedded title="x" /></>);'
    ),
    fx(
      'hideTitle only inside an expression',
      PAGE,
      'const a = <WizardShell embedded={embedded} title={hideTitle ? "a" : "b"} />;'
    ),
  ],
  'thin-scrollbar': [
    fx(
      'overflowY auto in a slot',
      UIC_STYLE,
      "const useStyles = makeStyles({\n  list: { overflowY: 'auto', height: '100%' },\n});"
    ),
    fx('overflow scroll', UIC_STYLE, "export const useStyles = makeStyles({ body: { overflow: 'scroll' } });"),
    fx('overflowX auto', UIC_STYLE, "const s = makeStyles({ row: { display: 'flex', overflowX: 'auto' } });"),
    fx('a quoted kebab key', UIC_STYLE, "const s = makeStyles({ row: { 'overflow-y': 'auto' } });"),
    fx(
      'a thin spread in a different slot does not help',
      UIC_STYLE,
      "const s = makeStyles({\n  a: { overflowY: 'auto' },\n  b: { overflowY: 'auto', ...thinScrollbarStyle },\n});"
    ),
    fx(
      'overflow inside a nested selector of a slot with no spread',
      UIC_STYLE,
      "const s = makeStyles({ pane: { ':hover': { overflowY: 'auto' } } });"
    ),
    fx('a mixed value', UIC_STYLE, "const s = makeStyles({ pane: { overflow: 'hidden auto' } });"),
    fx(
      'a scrollbar set thin by hand, not hidden',
      UIC_STYLE,
      "const s = makeStyles({ pane: { overflowY: 'auto', scrollbarWidth: 'thin' } });"
    ),
    fx(
      'a hidden scrollbar in a different slot does not help',
      UIC_STYLE,
      "const s = makeStyles({\n  a: { overflowY: 'auto' },\n  b: { overflowX: 'auto', scrollbarWidth: 'none' },\n});"
    ),
  ],
  'step-subtitle-style': [
    fx(
      'a stepSubtitle slot in a step file',
      WIZ,
      'const s = makeStyles({\n  stepSubtitle: { color: tokens.colorNeutralForeground3 },\n});'
    ),
    fx('a quoted key', WIZ, "const s = { 'stepSubtitle': { margin: 0 } };"),
    fx(
      'a stepSubtitle slot outside UIC',
      'src/client/shared/Spaarke.AI.Widgets/src/widgets/W.tsx',
      'const s = makeStyles({ stepSubtitle: {} });'
    ),
    fx(
      'a stepSubtitle slot in another file of the Wizard folder',
      `${UIC}/components/Wizard/WizardShell.tsx`,
      'const s = makeStyles({ stepSubtitle: { margin: 0 } });'
    ),
  ],
  'hex-colour': [
    fx('a 6-digit hex', UIC_STYLE, "const s = makeStyles({ a: { color: '#0f6cbd' } });"),
    fx('a 3-digit hex', UIC_STYLE, "const s = { color: '#fff' };"),
    fx('an upper-case 8-digit hex', UIC_STYLE, 'const s = { color: "#FF000080" };'),
    fx('a 4-digit hex', UIC_STYLE, "const s = { color: '#f00a' };"),
    fx('a hex inside a template literal', UIC_STYLE, 'const s = `1px solid #ccc`;'),
    fx('a hex in a value with other text', UIC_STYLE, "const s = { border: '1px solid #d13438' };"),
    fx('a css file', `${UIC}/styles/seeded.css`, '.a { color: #123456; }'),
  ],
  'auto-theme-value': [
    fx('a union type', UIC_STYLE, "export type ThemePreference = 'light' | 'dark' | 'auto';"),
    fx('a union in the other order', UIC_STYLE, 'type T = "auto" | "light" | "dark";'),
    fx('a comparison', PAGE, "if (themePreference === 'auto') { follow(); }"),
    fx('a reversed comparison', PAGE, "if ('auto' === pref.theme) { follow(); }"),
    fx('an assignment', PAGE, "const theme = 'auto';"),
    fx('an object key', PAGE, "const s = { themePreference: 'auto' };"),
    fx('a list', WEB_RESOURCE, "var choices = ['light', 'dark', 'auto'];"),
    fx('a call', PAGE, "setTheme('auto');"),
    fx('a storage write', WEB_RESOURCE, "localStorage.setItem(THEME_STORAGE_KEY, 'auto');"),
    fx(
      'a case in a theme switch',
      WEB_RESOURCE,
      "switch (v) { case 'dark': a(); break; case 'auto': b(); }\nvar theme = 1;"
    ),
  ],
  'pcf-color-scheme': [
    fx('a JSX provider with no className', PCF_HOST, 'const a = <FluentProvider theme={theme}>x</FluentProvider>;'),
    fx(
      'a JSX provider with colorScheme inline (does not reach portals)',
      PCF_HOST,
      "const a = <FluentProvider theme={theme} style={{ colorScheme: isDark ? 'dark' : 'light' }}>x</FluentProvider>;"
    ),
    fx(
      'a JSX provider with an unrelated className',
      PCF_HOST,
      'const a = <FluentProvider theme={theme} className={styles.root}>x</FluentProvider>;'
    ),
    fx(
      'a createElement provider with no className',
      PCF,
      "ReactDOM.render(React.createElement(FluentProvider, { theme, style: { width: '100%' } }, app), el);"
    ),
    fx(
      'a createElement provider with the class and an inline colorScheme',
      PCF,
      "React.createElement(FluentProvider, { theme, className: getColorSchemeClassName(), style: { colorScheme: 'dark' } }, app);"
    ),
    fx(
      'a createElement provider whose props are a variable',
      PCF,
      'React.createElement(FluentProvider, providerProps, app);'
    ),
    fx(
      'the second of two providers has no class',
      PCF_HOST,
      'const a = <FluentProvider theme={t} className={colorSchemeClassName}>x</FluentProvider>;\nconst b = <FluentProvider theme={t}>y</FluentProvider>;'
    ),
  ],
};

const MUST_NOT_FIRE: Readonly<Record<ThemeGuardRule, readonly IFixture[]>> = {
  'prefers-color-scheme': [
    fx(
      'an Office add-in (Office owns its theming)',
      'src/client/office-addins/outlook/src/theme.ts',
      "window.matchMedia('(prefers-color-scheme: dark)')"
    ),
    fx(
      'a line comment that names it',
      PCF,
      '// OS prefers-color-scheme is intentionally NOT consulted\nexport const x = 1;'
    ),
    fx('a block comment that names it', PCF, '/* never read prefers-color-scheme */ export const x = 1;'),
    fx(
      'an html comment that names it',
      'src/solutions/Seeded/dialog.html',
      '<!-- no prefers-color-scheme here --><p>hi</p>'
    ),
    fx(
      'a css comment that names it',
      'src/solutions/Seeded/styles.css',
      '/* prefers-color-scheme removed */ .a { color: red; }'
    ),
    fx(
      'a forced-colors media query (C18 high contrast)',
      'src/solutions/Seeded/styles.css',
      '@media (forced-colors: active) { .a { border: 1px solid CanvasText; } }'
    ),
    fx(
      'a -ms-high-contrast media query (C18 high contrast)',
      'src/solutions/Seeded/styles.css',
      '@media (-ms-high-contrast: active) { .a { border: 1px solid; } }'
    ),
    fx(
      'another media feature',
      'src/solutions/Seeded/styles.css',
      '@media (prefers-reduced-motion: reduce) { .a { animation: none; } }'
    ),
    fx(
      'a Python report (not an extension the rule scans)',
      'src/accelerators/core/engines/review_visuals.py',
      'CSS = "@media (prefers-color-scheme:dark){body{}}"'
    ),
    fx('a file outside src', 'tools/theme.ts', "matchMedia('(prefers-color-scheme: dark)')"),
  ],
  'spaarke_theme-key': [
    fx('the right key', PAGE, "localStorage.getItem('spaarke-theme');"),
    fx('the exported constant', PAGE, 'localStorage.getItem(THEME_STORAGE_KEY);'),
    fx('a longer name that contains the text', PAGE, "const k = 'sprk_spaarke_themes';"),
    fx('a comment that names the old key', PAGE, "// the old key was spaarke_theme\nconst k = 'spaarke-theme';"),
    fx('a block comment', WEB_RESOURCE, '/* spaarke_theme is gone */ var a = 1;'),
    fx('the wrong key outside src', 'docs/notes.md', 'spaarke_theme was removed'),
  ],
  'local-theme-detector': [
    fx(
      'themeStorage.ts itself (the one home)',
      THEME_STORAGE_FILE,
      'export function getEffectiveDarkMode(context?: unknown): boolean { return false; }\nexport function getUserThemePreference() { return "light"; }'
    ),
    fx('a call', PAGE, 'const dark = getEffectiveDarkMode(context);'),
    fx(
      'an import alias',
      PCF,
      "import { getEffectiveDarkMode as sharedGetEffectiveDarkMode } from '@spaarke/ui-components/dist/utils/themeStorage';"
    ),
    fx(
      'a plain re-export of the import',
      PCF,
      "import { getUserThemePreference } from './x';\nexport { getUserThemePreference };"
    ),
    fx('a re-export from a module', PCF, "export { getUserThemePreference } from './x';"),
    fx(
      'a longer name',
      PAGE,
      'export function getEffectiveDarkModeForFrame() { return false; }\nconst getUserThemePreferenceLabel = 1;'
    ),
    fx('a comment', PAGE, '// function getEffectiveDarkMode() is in themeStorage\nexport const x = 1;'),
    fx('a string', PAGE, "const hint = 'function getUserThemePreference()';"),
    fx('a call at the start of a statement', PAGE, 'getEffectiveDarkMode(context) ? a() : b();'),
    fx(
      'an object property that holds the shared function',
      PAGE,
      'export default { getEffectiveDarkMode, getUserThemePreference };'
    ),
  ],
  'wizard-hide-title': [
    fx(
      'hideTitle with an expression',
      WIZ,
      'const a = <WizardShell title="x" hideTitle={embedded} onClose={close} />;'
    ),
    fx('a bare hideTitle', PAGE, 'const a = <WizardShell hideTitle title="x" />;'),
    fx(
      'a modal WizardShell (no embedded) draws its own title',
      WIZ,
      'const a = <WizardShell open title="x" onClose={close} />;'
    ),
    fx(
      'embedded only inside an expression is not the attribute',
      PAGE,
      'const a = <WizardShell title={embedded ? "a" : "b"} />;'
    ),
    fx(
      'hideTitle after an arrow-function attribute (a > inside braces)',
      PAGE,
      'const a = <WizardShell onClose={() => close()} hideTitle={embedded}>x</WizardShell>;'
    ),
    fx(
      'hideTitle on an InvoiceSubmissionWizard',
      WIZ,
      'const a = <InvoiceSubmissionWizard hideTitle={embedded} matterId={id} />;'
    ),
    fx(
      'a multi-line element with hideTitle',
      PAGE,
      'const a = (\n  <WizardShell\n    title="x"\n    hideTitle={embedded}\n  />\n);'
    ),
    fx(
      'a comment holding the element',
      PAGE,
      '// <WizardShell title="x" />\n/* <InvoiceSubmissionWizard /> */\nexport const x = 1;'
    ),
    fx('a string holding the element', PAGE, 'const hint = \'<WizardShell title="x" />\';'),
    fx('a longer element name', PAGE, 'const a = <WizardShellFooter />;'),
    fx('a type argument', PAGE, 'const r = useRef<WizardShell>(null);'),
    fx('a namespaced element', PAGE, 'const a = <Wizards.WizardShell title="x" />;'),
    fx(
      'a page outside the two roots',
      'src/client/code-pages/Seeded/src/App.tsx',
      'const a = <WizardShell title="x" />;'
    ),
    fx('a .ts file', 'src/solutions/Seeded/src/helpers.ts', 'const a = "<WizardShell />";'),
  ],
  'thin-scrollbar': [
    fx(
      'thinScrollbarStyle spread in the slot',
      UIC_STYLE,
      "const s = makeStyles({ a: { overflowY: 'auto', ...thinScrollbarStyle } });"
    ),
    fx(
      'thinScrollbarDescendantStyle spread in the slot',
      UIC_STYLE,
      "const s = makeStyles({ a: { overflow: 'auto', ...thinScrollbarDescendantStyle } });"
    ),
    fx(
      'a namespaced spread',
      UIC_STYLE,
      "const s = makeStyles({ a: { overflowX: 'scroll', ...scrollbar.thinScrollbarStyle } });"
    ),
    fx(
      'the spread before the overflow',
      UIC_STYLE,
      "const s = makeStyles({ a: { ...thinScrollbarStyle, height: '100%', overflowY: 'auto' } });"
    ),
    fx(
      'a scrollbar hidden on purpose',
      UIC_STYLE,
      "const s = makeStyles({ a: { overflowX: 'auto', scrollbarWidth: 'none', '::-webkit-scrollbar': { display: 'none' } } });"
    ),
    fx(
      'a hidden scrollbar under a quoted kebab key',
      UIC_STYLE,
      "const s = makeStyles({ a: { overflowY: 'scroll', 'scrollbar-width': 'none' } });"
    ),
    fx('overflow hidden', UIC_STYLE, "const s = makeStyles({ a: { overflow: 'hidden' } });"),
    fx(
      'overflow visible and clip',
      UIC_STYLE,
      "const s = makeStyles({ a: { overflowY: 'visible', overflowX: 'clip' } });"
    ),
    fx('an inline style object (not a slot)', UIC_STYLE, "const a = <div style={{ overflowY: 'auto' }} />;"),
    fx('a comment', UIC_STYLE, "// overflowY: 'auto'\nconst s = makeStyles({ a: { color: 'red' } });"),
    fx('a string that names it', UIC_STYLE, "const s = makeStyles({ a: { content: 'overflow: auto' } });"),
    fx('a file with overflow but no makeStyles', UIC_STYLE, "export const rowStyle = { overflowY: 'auto' };"),
    fx('a slot outside UIC', PAGE, "const s = makeStyles({ a: { overflowY: 'auto' } });"),
    fx(
      'a UIC test helper path under src/solutions',
      'src/solutions/Seeded/src/styles.ts',
      "const s = makeStyles({ a: { overflow: 'scroll' } });"
    ),
  ],
  'step-subtitle-style': [
    fx('WizardStepHeader itself', WIZARD_STEP_HEADER_FILE, "const s = makeStyles({ stepSubtitle: { color: 'red' } });"),
    fx('a usage of the style', WIZ, '<Text className={styles.stepSubtitle}>x</Text>'),
    fx('a type member', WIZ, 'interface P { stepSubtitle: string; }'),
    fx('a prop', WIZ, '<WizardStepHeader title="x" stepSubtitle="y" />'),
    fx('another key name', WIZ, "const s = makeStyles({ subtitle: { color: 'red' }, stepSubtitleRow: {} });"),
    fx('a comment', WIZ, '// stepSubtitle: { margin: 0 }\nexport const x = 1;'),
    fx('a string', WIZ, "const hint = 'stepSubtitle: {';"),
    fx('a member access that ends in the name', WIZ, 'const a = props.stepSubtitle: {};'),
  ],
  'hex-colour': [
    fx('a Fluent token', UIC_STYLE, 'const s = { color: tokens.colorNeutralForeground1 };'),
    fx('rgb and rgba', UIC_STYLE, "const s = { color: 'rgba(0, 0, 0, 0.5)', background: 'rgb(1,2,3)' };"),
    fx('a comment', UIC_STYLE, '// color: #ff0000\n/* #abc */\nexport const x = 1;'),
    fx('an issue number outside a string', UIC_STYLE, 'export const x = 1; // see #3358'),
    fx('a url fragment', UIC_STYLE, "const s = { fill: 'url(#gradient)', clipPath: 'url(#a1b)' };"),
    fx('an anchor', UIC_STYLE, 'const a = <a href="#section-1">x</a>;'),
    fx('a longer word after the hash', UIC_STYLE, "const s = '#abcdefg';"),
    fx('an HTML entity', UIC_STYLE, "const s = 'it&#8217;s';"),
    fx('a hash selector word', UIC_STYLE, "const s = '#root';"),
    fx('a hex outside UIC', PAGE, "const s = { color: '#fff' };"),
    fx('a hex in a .tsx outside strings (private field)', UIC_STYLE, 'class A { #abc = 1; }'),
    fx(
      'forced-colors sys colours',
      UIC_STYLE,
      "const s = { '@media (forced-colors: active)': { color: 'CanvasText' } };"
    ),
  ],
  'auto-theme-value': [
    fx('overflow auto', UIC_STYLE, "const s = { overflow: 'auto' };"),
    fx('height and width auto', UIC_STYLE, 'const s = { height: \'auto\', width: "auto" };'),
    fx('a margin and a flex shorthand', UIC_STYLE, "const s = { margin: '0 auto', flex: '1 1 auto' };"),
    fx(
      'pointer events and scroll behaviour',
      UIC_STYLE,
      "const s = { pointerEvents: 'auto', scrollBehavior: 'auto' };"
    ),
    fx(
      'a provider with a theme prop and an auto style on the line',
      PAGE,
      "const a = <FluentProvider theme={theme} style={{ height: 'auto' }}>x</FluentProvider>;"
    ),
    fx('a union of auto with non-theme members', UIC_STYLE, "type Overflow = 'auto' | 'hidden' | 'visible';"),
    fx('a list of auto with non-theme members', UIC_STYLE, "const modes = ['auto', 'manual', 'off'];"),
    fx('a comment', PAGE, "// 'auto' was removed\n/* themePreference === 'auto' */\nexport const x = 1;"),
    fx('a case auto in a file that handles no theme', WEB_RESOURCE, "switch (v) { case 'auto': a(); break; }"),
    fx(
      'a high-contrast selection (C18)',
      UIC_STYLE,
      "if (tokenTheme === 'TeamsHighContrast') { return teamsHighContrastTheme; }\nreturn isDark ? webDarkTheme : webLightTheme;"
    ),
    fx(
      'a light or dark theme comparison',
      PAGE,
      "if (theme === 'dark') { dark(); }\nconst t = pref === 'light' ? 1 : 2;"
    ),
    fx('a Fluent Text with auto-sizing', PAGE, 'const a = <Textarea resize="auto" />;'),
    fx(
      'a file outside the three roots',
      'src/client/pcf/Seeded/control/index.ts',
      "export type ThemePreference = 'light' | 'dark' | 'auto';"
    ),
    fx(
      'a .tsx under the web resource root name only by prefix',
      'src/client/webresources/css/sprk.ts',
      "const theme = 'auto';"
    ),
  ],
  'pcf-color-scheme': [
    fx(
      'a JSX provider with the hook class',
      PCF_HOST,
      'const a = <FluentProvider theme={theme} className={colorSchemeClassName}>x</FluentProvider>;'
    ),
    fx(
      'a JSX provider with the helper class and a size style',
      PCF_HOST,
      "const a = <FluentProvider theme={theme} className={getColorSchemeClassName(isDark)} style={{ width: '100%' }}>x</FluentProvider>;"
    ),
    fx(
      'a createElement provider with the helper class',
      PCF,
      'React.createElement(FluentProvider, { theme, className: getColorSchemeClassName(), style: PCF_HOST_PROVIDER_STYLE }, app);'
    ),
    fx(
      'an arrow function with a > before the class attribute',
      PCF_HOST,
      'const a = <FluentProvider theme={theme} onClick={() => n > 1} className={colorSchemeClassName}>x</FluentProvider>;'
    ),
    fx(
      'a provider outside the PCF root (a code page owns its page root)',
      PAGE,
      'const a = <FluentProvider theme={theme}>x</FluentProvider>;'
    ),
    fx(
      'a storybook story',
      'src/client/pcf/SeededControl/stories/Seeded.stories.tsx',
      'const a = <FluentProvider theme={theme}>x</FluentProvider>;'
    ),
    fx(
      'a provider named only in a comment',
      PCF,
      '// wrap it in a <FluentProvider theme={theme}>\nexport const x = 1;'
    ),
    fx('a provider named only in a string', PCF, "const msg = 'render <FluentProvider theme={theme}> first';"),
    fx(
      'a type import of FluentProvider props',
      PCF_HOST,
      "import type { FluentProviderProps } from '@fluentui/react-components';"
    ),
  ],
};

/** Smallest control counts per rule: deleting a control below these fails the suite. */
const MIN_MUST_FIRE: Readonly<Record<ThemeGuardRule, number>> = {
  'prefers-color-scheme': 6,
  'spaarke_theme-key': 6,
  'local-theme-detector': 7,
  'wizard-hide-title': 6,
  'thin-scrollbar': 9,
  'step-subtitle-style': 4,
  'hex-colour': 7,
  'auto-theme-value': 10,
  'pcf-color-scheme': 7,
};
const MIN_MUST_NOT_FIRE: Readonly<Record<ThemeGuardRule, number>> = {
  'prefers-color-scheme': 10,
  'spaarke_theme-key': 6,
  'local-theme-detector': 10,
  'wizard-hide-title': 14,
  'thin-scrollbar': 14,
  'step-subtitle-style': 8,
  'hex-colour': 12,
  'auto-theme-value': 14,
  'pcf-color-scheme': 9,
};

describe('theme guards - controls (each rule can fire, and can stay quiet)', () => {
  it('there are exactly the nine FR-24 rules', () => {
    expect([...RULE_IDS].sort()).toEqual(
      [
        'auto-theme-value',
        'hex-colour',
        'local-theme-detector',
        'pcf-color-scheme',
        'prefers-color-scheme',
        'spaarke_theme-key',
        'step-subtitle-style',
        'thin-scrollbar',
        'wizard-hide-title',
      ].sort()
    );
    expect(Object.keys(RULES).sort()).toEqual([...RULE_IDS].sort());
  });

  describe.each(RULE_IDS.map(rule => [rule] as const))('%s', rule => {
    it('keeps its must-fire controls (a count assertion: deleting one fails here)', () => {
      expect(MUST_FIRE[rule].length).toBeGreaterThanOrEqual(MIN_MUST_FIRE[rule]);
    });

    it('keeps its must-not-fire controls (a count assertion: deleting one fails here)', () => {
      expect(MUST_NOT_FIRE[rule].length).toBeGreaterThanOrEqual(MIN_MUST_NOT_FIRE[rule]);
    });

    it.each(MUST_FIRE[rule].map(c => [c.label, c] as const))('must fire: %s', (_label, c) => {
      expect(findRawViolations([{ file: c.file, source: c.source }]).map(v => v.rule)).toContain(rule);
      expect(RULES[rule]({ file: c.file, source: c.source })).toBe(true);
    });

    it.each(MUST_NOT_FIRE[rule].map(c => [c.label, c] as const))('must not fire: %s', (_label, c) => {
      expect(RULES[rule]({ file: c.file, source: c.source })).toBe(false);
    });
  });

  describe('rule 4 reports the element by rule and file', () => {
    it('names the rule and the file for a seeded WizardShell', () => {
      const f = fx('seed', WIZ, 'const a = <WizardShell embedded title="x" />;');
      expect(findRawViolations([{ file: f.file, source: f.source }])).toEqual([
        { rule: 'wizard-hide-title', file: WIZ },
      ]);
    });

    it('reports a file once even with several elements, and fires when only one of two has hideTitle', () => {
      const source = 'const a = <WizardShell embedded hideTitle />;\nconst b = <WizardShell embedded title="y" />;';
      expect(findRawViolations([{ file: PAGE, source }])).toEqual([{ rule: 'wizard-hide-title', file: PAGE }]);
    });
  });

  describe('rule 5 counts slots', () => {
    it('counts only the slot without a thin spread', () => {
      const source =
        "const s = makeStyles({\n  a: { overflowY: 'auto', ...thinScrollbarStyle },\n  b: { overflowX: 'scroll' },\n  c: { overflow: 'hidden' },\n});";
      expect(slotsWithoutThinScrollbar(source)).toBe(1);
    });

    it('reads two makeStyles calls in one file', () => {
      const source =
        "const a = makeStyles({ x: { overflow: 'auto' } });\nconst b = makeStyles({ y: { overflow: 'auto', ...thinScrollbarStyle } });";
      expect(slotsWithoutThinScrollbar(source)).toBe(1);
    });
  });

  describe('named exclusions', () => {
    it('removes an excluded violation and reports an exclusion that excuses nothing', () => {
      const v: IViolation = { rule: 'hex-colour', file: 'src/a.ts' };
      expect(applyExclusions([v], [v])).toEqual({ remaining: [], staleExclusions: [] });
      expect(applyExclusions([], [v])).toEqual({ remaining: [], staleExclusions: ['hex-colour src/a.ts'] });
      expect(applyExclusions([v], [{ rule: 'prefers-color-scheme', file: v.file }]).remaining).toEqual([v]);
    });
  });

  describe('the comment and string walk', () => {
    it('keeps a // and a /* that sit inside strings, and drops real comments', () => {
      const out = stripComments(`const a = "x // y"; // gone\nconst b = 'image/*'; /* gone */ const c = 1;`);
      expect(out).toContain('"x // y"');
      expect(out).toContain("'image/*'");
      expect(out).not.toContain('gone');
      expect(out).toContain('const c = 1;');
    });

    it('keeps the line count in every view', () => {
      const source = 'a\n/* one\ntwo */\nb // x\nc `t\n${u}` "s"';
      for (const view of ['noComments', 'code', 'strings'] as const) {
        expect(viewOf(source, view).split('\n')).toHaveLength(source.split('\n').length);
      }
    });

    it('code view blanks string text; strings view keeps only string text', () => {
      expect(codeOnly(`const a = "abc";`)).toBe(`const a = "   ";`);
      expect(stringsOnly(`const a = "abc"; x = 1;`)).toBe(`${' '.repeat(10)}"abc"${' '.repeat(8)}`);
    });

    it('walks a template literal: text is a string, ${...} is code', () => {
      expect(codeOnly('const t = `http://x ${a /* c */ + b} // y`; const z = 1;')).toContain('const z = 1;');
      expect(stringsOnly('const t = `1px #fff ${a + b}`;')).toContain('#fff');
      expect(stringsOnly('const t = `${ "#abc" }`;')).toContain('#abc');
    });

    it('ends an unterminated quote string at the line end', () => {
      expect(codeOnly("const a = <p>Don't</p>;\nconst b = 2;")).toContain('const b = 2;');
    });
  });

  describe('the ratchet', () => {
    const v: IViolation = { rule: 'hex-colour', file: 'src/client/shared/Spaarke.UI.Components/src/theme/old.ts' };

    it('passes a violation that is in the baseline', () => {
      expect(applyBaseline([v], [v])).toEqual({ unlisted: [], stale: [] });
    });

    it('fails a new violation, naming rule and file', () => {
      expect(applyBaseline([v], [])).toEqual({
        unlisted: ['hex-colour src/client/shared/Spaarke.UI.Components/src/theme/old.ts'],
        stale: [],
      });
    });

    it('fails a baseline entry that no longer violates', () => {
      expect(applyBaseline([], [v])).toEqual({
        unlisted: [],
        stale: ['hex-colour src/client/shared/Spaarke.UI.Components/src/theme/old.ts'],
      });
    });

    it('lists a violation by rule: a file in the baseline for one rule is not excused for another', () => {
      const other: IViolation = { rule: 'auto-theme-value', file: v.file };
      expect(applyBaseline([v, other], [v])).toEqual({
        unlisted: ['auto-theme-value src/client/shared/Spaarke.UI.Components/src/theme/old.ts'],
        stale: [],
      });
    });
  });

  describe('the baseline file format', () => {
    it('reads `rule|path|reason` lines, skips blanks and comments, and keeps a | inside the reason', () => {
      const text =
        '# header\r\n\r\nhex-colour|src/a.ts|brand ramp | defined here\r\nauto-theme-value|src/b.ts|a reason that is long enough\r\n';
      expect(parseBaseline(text)).toEqual({
        entries: [
          { rule: 'hex-colour', file: 'src/a.ts', reason: 'brand ramp | defined here' },
          { rule: 'auto-theme-value', file: 'src/b.ts', reason: 'a reason that is long enough' },
        ],
        malformed: [],
      });
    });

    it('reports a line with no reason, a short reason, an unknown rule or no path', () => {
      const bad = [
        'hex-colour|src/a.ts',
        'hex-colour|src/a.ts|short',
        'no-such-rule|src/a.ts|a reason that is long enough',
        'hex-colour||a reason that is long enough',
      ];
      expect(parseBaseline(bad.join('\n')).malformed).toEqual(bad);
    });
  });

  describe('the scope', () => {
    it.each([
      ['src/solutions/X/src/App.tsx', true],
      ['src/solutions/X/src/App.test.tsx', false],
      ['src/solutions/X/jest.setup.js', false],
      ['src/solutions/X/jest.config.js', false],
      ['src/solutions/X/src/image.png', false],
      ['src/solutions/X/package.json', true],
    ])('%s scanned: %s', (file, scanned) => {
      expect(isScannedPath(file)).toBe(scanned);
    });

    it('treats a bundle.js and a minified file as generated output, and ordinary source as source', () => {
      expect(isGeneratedOutput('src/client/pcf/X/Solution/Controls/c/bundle.js', 'var a=1;')).toBe(true);
      expect(isGeneratedOutput('src/dataverse/solutions/M/WebResources/page.html', 'x'.repeat(25000))).toBe(true);
      expect(isGeneratedOutput('src/dataverse/solutions/M/WebResources/page.html', 'x\n'.repeat(20000))).toBe(false);
      expect(isGeneratedOutput('src/solutions/X/src/App.tsx', 'const a = 1;\n')).toBe(false);
    });
  });
});
