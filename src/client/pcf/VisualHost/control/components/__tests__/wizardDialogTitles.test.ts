/**
 * FR-17: the VisualHost "+" passes the same `navigateTo` dialog title as the ribbon launches for the same wizard page.
 *
 * The ribbon scripts are classic web resources (plain JS) and cannot share a constant with this TypeScript control, so
 * this suite reads them as text and holds the two sides equal. Changing a title on either side fails it.
 *  - `sprk_secure_child_ribbon.js` `ns.WIZARDS`: `{ page: "...", title: "..." }` per child table.
 *  - `sprk_wizard_commands.js`: `openWizardWithBff(primaryControl, "<page>", data, "<title>")` calls.
 *
 * VisualHostRoot.tsx is read as text too (not imported): importing it pulls in the PCF-build-generated
 * `generated/ManifestTypes` and the whole shared-library graph, which jest cannot resolve without a PCF build.
 */
import * as fs from 'fs';
import * as path from 'path';

// control/components/__tests__ -> src/client
const CLIENT_ROOT = path.resolve(__dirname, '../../../../..');
const SECURE_CHILD_RIBBON = path.join(CLIENT_ROOT, 'webresources/js/sprk_secure_child_ribbon.js');
const WIZARD_COMMANDS = path.join(CLIENT_ROOT, 'webresources/js/sprk_wizard_commands.js');
const VISUALHOST_ROOT = path.resolve(__dirname, '../VisualHostRoot.tsx');

const read = (file: string): string => fs.readFileSync(file, 'utf8');

/** Parses `const <name>: ... = { key: 'value', ... };` string-to-string map literals out of VisualHostRoot.tsx. */
function parseMap(source: string, name: string): Record<string, string> {
  const block = new RegExp(`const ${name}\\b[^=]*=\\s*\\{([^}]*)\\}`).exec(source);
  if (!block) throw new Error(`${name} not found in VisualHostRoot.tsx`);
  const map: Record<string, string> = {};
  const entry = /['"]?([\w-]+)['"]?\s*:\s*'([^']+)'/g;
  let m: RegExpExecArray | null;
  while ((m = entry.exec(block[1])) !== null) map[m[1]] = m[2];
  return map;
}

function ribbonWizardTitles(): Record<string, string> {
  const titles: Record<string, string> = {};
  const re = /page:\s*"([^"]+)"\s*,\s*title:\s*"([^"]+)"/g;
  const text = read(SECURE_CHILD_RIBBON);
  let m: RegExpExecArray | null;
  while ((m = re.exec(text)) !== null) titles[m[1]] = m[2];
  return titles;
}

function wizardCommandTitles(): Record<string, string[]> {
  const titles: Record<string, string[]> = {};
  const re = /openWizardWithBff\(\s*[^,]+,\s*"(sprk_[a-z]+)"\s*,\s*[^,]+,\s*"([^"]+)"/g;
  const text = read(WIZARD_COMMANDS);
  let m: RegExpExecArray | null;
  while ((m = re.exec(text)) !== null) {
    const list = (titles[m[1]] ??= []);
    if (!list.includes(m[2])) list.push(m[2]);
  }
  return titles;
}

const source = read(VISUALHOST_ROOT);
const keyToPage = parseMap(source, 'WIZARD_KEY_TO_PAGE');
const pageToTitle = parseMap(source, 'WIZARD_PAGE_TO_TITLE');
const pages = Array.from(new Set(Object.values(keyToPage)));

describe('VisualHost "+" wizard dialog titles match the ribbon scripts (FR-17)', () => {
  it('has a title for every page the "+" can open, and no title for a page it cannot', () => {
    expect(pages.length).toBeGreaterThanOrEqual(3);
    expect([...pages].sort()).toEqual(Object.keys(pageToTitle).sort());
  });

  it('pins the three expected titles', () => {
    expect(pageToTitle).toEqual({
      sprk_createeventwizard: 'Create New Event',
      sprk_createinvoicewizard: 'Create New Invoice',
      sprk_createreportcardwizard: 'Create New Report Card',
    });
  });

  it('passes the mapped title in the navigateTo options of the "+" launch', () => {
    expect(source).toMatch(/const navOptions = \{[^}]*\btitle:\s*WIZARD_PAGE_TO_TITLE\[page\]/);
  });

  it('reads the wizard entries from sprk_secure_child_ribbon.js ns.WIZARDS', () => {
    expect(Object.keys(ribbonWizardTitles())).toEqual(expect.arrayContaining(pages));
  });

  it.each(pages)('%s has the same title in the VisualHost "+" and in sprk_secure_child_ribbon.js', page => {
    expect(ribbonWizardTitles()[page]).toBe(pageToTitle[page]);
  });

  it.each(pages)('%s has the same title in sprk_wizard_commands.js wherever that script launches it', page => {
    const launched = wizardCommandTitles()[page];
    if (!launched) return; // e.g. the invoice wizard is launched only from the secure child ribbon
    expect(launched).toEqual([pageToTitle[page]]);
  });
});
