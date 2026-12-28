/**
 * Guard: the Procedures page never writes Dataverse and never calls the BFF around `authenticatedFetch` (ebilling-r1 task 196, acceptance
 * criterion 3; ADR-002, ADR-028). Patterned after `Spaarke.UI.Components/src/__tests__/architecture/noClientRegistryCreate.test.ts`: every
 * `.ts` / `.tsx` file of the page's `src/` (tests skipped), and the shared read-only data service it uses, is read with its comments
 * removed, and must not contain
 *
 * - a `<receiver>.createRecord(` / `.updateRecord(` / `.deleteRecord(` call, on any receiver (`Xrm.WebApi`, `webApi()`, a data service); the
 *   read-only data service DEFINES those members only to reject them, which is not a call;
 * - a raw `fetch(` call (every BFF call goes through the injected `authenticatedFetch`).
 *
 * Must-fire and must-not-fire controls run the same scan on fixed text, and the scan must read the page's files (a scan of nothing fails).
 *
 * Enforced by: this test, in the page's `npm test`.
 */

import * as fs from 'fs';
import * as path from 'path';

const SRC = path.resolve(__dirname, '..');
const WRITE_CALL = /\.\s*(createRecord|updateRecord|deleteRecord)\s*\(/;
const RAW_FETCH = /(^|[^.\w])fetch\s*\(/;

function stripComments(text: string): string {
  return text.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:'"`])\/\/.*$/gm, '$1');
}

export function violations(text: string): string[] {
  const code = stripComments(text);
  const out: string[] = [];
  const write = code.match(WRITE_CALL);
  if (write) out.push(write[1]);
  if (RAW_FETCH.test(code)) out.push('fetch');
  return out;
}

function sourceFiles(dir: string): string[] {
  return fs.readdirSync(dir, { withFileTypes: true }).flatMap(e => {
    const full = path.join(dir, e.name);
    if (e.isDirectory()) return e.name === '__tests__' ? [] : sourceFiles(full);
    return /\.tsx?$/.test(e.name) && !e.name.endsWith('.d.ts') ? [full] : [];
  });
}

describe('the scan itself', () => {
  it('must fire on a write call on any receiver, and on a raw fetch', () => {
    expect(violations('Xrm.WebApi.createRecord("sprk_procedure", {})')).toEqual(['createRecord']);
    expect(violations('webApi().updateRecord(t, id, {})')).toEqual(['updateRecord']);
    expect(violations('await data . deleteRecord ("x", id)')).toEqual(['deleteRecord']);
    expect(violations('const r = await fetch(url, { headers })')).toEqual(['fetch']);
  });

  it('must not fire on a member that rejects writes, on comments, or on authenticatedFetch / fetchFn', () => {
    expect(violations('createRecord: () => Promise.reject(new Error(READ_ONLY)),')).toEqual([]);
    expect(violations('// Xrm.WebApi.createRecord(x)\n/* fetch(url) */')).toEqual([]);
    expect(violations('await authenticatedFetch(url); await fetchFn(url, init); api.fetchFile(id);')).toEqual([]);
  });
});

describe('the Procedures page source', () => {
  // The read-only data service lives in the e-billing pages' shared folder (#2866); it is scanned with the page's own files.
  const files = [...sourceFiles(SRC), path.resolve(SRC, '../../_ebilling-shared/readOnlyDataService.ts')];

  it('reads the page\'s files (a scan of nothing must not pass)', () => {
    const names = files.map(f => path.relative(SRC, f).replace(/\\/g, '/'));
    expect(names).toEqual(expect.arrayContaining(['main.tsx', 'App.tsx', 'services/procedureApi.ts', 'services/lookups.ts', 'services/procedureList.ts',
      '../../_ebilling-shared/readOnlyDataService.ts']));
  });

  it('contains no Dataverse create, update or delete, and no raw fetch', () => {
    const hits = files
      .map(f => ({ file: path.relative(SRC, f), found: violations(fs.readFileSync(f, 'utf8')) }))
      .filter(h => h.found.length > 0);
    expect(hits).toEqual([]);
  });
});
