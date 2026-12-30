/**
 * ADR-002 / FR-07: the page writes IP data only through /api/ip/admin. A scan of the page's own source (not its tests) for any Xrm.WebApi
 * write, and for any BFF call outside the admin route group.
 */
import * as fs from 'fs';
import * as path from 'path';

const SRC = path.resolve(__dirname, '..');

function sourceFiles(dir: string): string[] {
  return fs.readdirSync(dir, { withFileTypes: true }).flatMap(entry => {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) return entry.name === '__tests__' ? [] : sourceFiles(full);
    return /\.tsx?$/.test(entry.name) ? [full] : [];
  });
}

const files = sourceFiles(SRC);
const read = (f: string) => fs.readFileSync(f, 'utf8');
/** Source without comments, so a sentence that names a forbidden call is not a use of it. */
const code = (f: string) => read(f).replace(/\/\*[\s\S]*?\*\//g, '').replace(/^\s*\/\/.*$/gm, '').replace(/\s\/\/ .*$/gm, '');

describe('no client write (ADR-002)', () => {
  it('scans the page source', () => {
    expect(files.length).toBeGreaterThan(8);
  });

  it('no Xrm.WebApi write method is named anywhere in the page', () => {
    const writes = /\b(createRecord|updateRecord|deleteRecord|upsertRecord|createMultiple|updateMultiple|execute|executeMultiple)\b/;
    for (const f of files) expect({ file: path.basename(f), hit: writes.exec(code(f))?.[0] ?? null }).toEqual({ file: path.basename(f), hit: null });
  });

  it('the only retrieve calls are in the read adapter and main.tsx', () => {
    const users = files.filter(f => /retrieve(Multiple)?Records?\b/.test(code(f))).map(f => path.basename(f)).sort();
    expect(users).toEqual(['ipAdminReads.ts', 'main.tsx']);
  });

  it('every BFF URL the page builds is under /api/ip/admin', () => {
    const api = code(path.join(SRC, 'services', 'ipAdminApi.ts'));
    const urls = [...api.matchAll(/`\$\{root\}[^`]*`/g)].map(m => m[0]);
    expect(urls.length).toBe(5); // numbering (read and set), filing types, renumber, unfinished (read)
    expect(api).toContain("`${baseUrl.replace(/\\/+$/, '')}/api/ip/admin`");
    for (const f of files.filter(f => path.basename(f) !== 'ipAdminApi.ts')) expect(code(f)).not.toMatch(/\/api\//);
  });
});
