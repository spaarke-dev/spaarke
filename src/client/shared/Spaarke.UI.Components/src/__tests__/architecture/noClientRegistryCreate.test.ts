/**
 * Guard: no client creates a record of a registry table straight through Dataverse
 * (field-mapping-server-write-path-r1 task 061, spec FR-27; ADR-002 WP-1/WP-2, ADR-038).
 *
 * Why. A table in the server's record-table registry (`RecordTableRules.cs`) is created by the BFF's record-creation
 * service, which decides the owner, applies field mapping (fill-only), stamps the filing and checks the caller's rights.
 * A client that creates such a row through `Xrm.WebApi` / `webApi` / `dataService` (or any client over them) skips all of
 * it: the row is owned by the user, unmapped and unstamped. Tasks 021-029 moved every wizard onto the BFF route; this scan
 * fails the build when a new wizard or a copied old snippet brings a direct create back.
 *
 * What it checks. Every `.ts` / `.tsx` file under `<repo>/src` (node_modules, dist, out, bin, obj, dot-directories, tests,
 * mocks and declaration files are skipped) must not contain a `<receiver>.createRecord(` call, on ANY receiver
 * (`Xrm.WebApi`, `webApi`, `context.webAPI`, `dataService`, an injected client, ...), whose first argument is a registry
 * table: a string literal, or an identifier the same file binds to one with a `const`. The BFF adapter,
 * `utils/adapters/bffChildWriteAdapter.ts`, is the one file that may name such a call. Comments are not read, so prose that
 * names the call is not a hit.
 *
 * Named exceptions (NAMED_EXCEPTIONS below: a path, its table and the reason): a client the BFF wraps at run time. Today
 * one, the upload pipeline's `DocumentRecordService`, which creates its `sprk_document` through an injected client whose
 * only host (`uploadOrchestrator.ts`) wraps it in `withBffChildCreates`. The real-tree tests prove the scan DOES see that
 * call, so the exception is a real must-fire-then-excused site, and that every exception still matches a call (none goes
 * stale).
 *
 * Where the table list comes from. Not from a second list kept here: the registry's own source, `RecordTableRules.cs`,
 * is read and every `Table = "..."` entry of it is a registry table. A server ArchTest
 * (`RecordOwnerAssignmentCensusTests.RegistryTableListParsedFromSource_MatchesTheRegistry`) pins that this same parse
 * equals the live registry, so the two cannot drift apart. The scan fails when it parses too few tables or none of the
 * known ones, and when it reads too few files: a guard that scans nothing must not pass.
 *
 * Known limits (shapes this scan cannot see): a table name that reaches `createRecord` through a variable, a parameter or
 * a computed value (the generic pass-through wrappers `xrmDataServiceAdapter`, `dataServiceWebApiAdapter`,
 * `EntityCreationService` and the `withBffChildCreates` decorator route the registry tables to the BFF at run time, and
 * their own tests pin it); a call whose receiver is itself a call or an index expression; a raw `fetch` POST to a Dataverse
 * entity set.
 *
 * Fix a failure by creating through the BFF (`createRecordViaBffWithWarnings` in `bffChildWriteAdapter.ts`, naming the host
 * record as the mapping source). Do not add an exception to make a build green: an exception is a client the BFF already
 * wraps, with the proof of it in its reason.
 *
 * Enforced by: this test, run by the package's jest suite (`npm test` in `src/client/shared/Spaarke.UI.Components`).
 */
import * as fs from 'fs';
import * as path from 'path';

/** The one file that may create a registry table: the BFF adapter (repository `src/`-relative, forward slashes). */
export const ALLOWED_ADAPTER = 'client/shared/Spaarke.UI.Components/src/utils/adapters/bffChildWriteAdapter.ts';

/** The registry's source, relative to the repository `src/`. */
export const REGISTRY_SOURCE = 'server/api/Sprk.Bff.Api/Services/RecordCreation/RecordTableRules.cs';

/**
 * The registry's other declarations: `RecordTableRules.{Area}.cs` beside `REGISTRY_SOURCE` (a partial class; the IP module's
 * tables live in `RecordTableRules.Ip.cs`, spaarke-ip-module-r1 task 021). Their `Table = "..."` entries are registry tables too.
 */
export const REGISTRY_PARTIAL_PATTERN = /^RecordTableRules\.[A-Za-z0-9]+\.cs$/;

/** The registry's full source: `REGISTRY_SOURCE` and every partial declaration beside it, joined. */
export function readRegistrySource(repoSrc: string): string {
  const main = path.join(repoSrc, ...REGISTRY_SOURCE.split('/'));
  const folder = path.dirname(main);
  const partials = fs
    .readdirSync(folder)
    .filter(name => REGISTRY_PARTIAL_PATTERN.test(name))
    .sort();
  return [main, ...partials.map(name => path.join(folder, name))].map(file => fs.readFileSync(file, 'utf8')).join('\n');
}

/** A scan that reads fewer files than this walked the wrong place. The repository's `src/` holds several thousand. */
const MIN_FILES = 500;

/** A named exception: a file whose create of `tables` goes through a client the BFF wraps at run time. */
export interface INamedException {
  /** Repository `src/`-relative path, forward slashes. */
  path: string;
  /** The registry tables the exception covers in that file; a create of another registry table there is still a hit. */
  tables: readonly string[];
  reason: string;
}

export const NAMED_EXCEPTIONS: readonly INamedException[] = [
  {
    path: 'client/shared/Spaarke.UI.Components/src/services/document-upload/DocumentRecordService.ts',
    tables: ['sprk_document'],
    reason:
      'The upload pipeline creates its sprk_document through the injected IDataverseClient. Its only host, ' +
      'solutions/DocumentUploadWizard uploadOrchestrator.ts, passes the client through withBffChildCreates, which sends the ' +
      'create to POST /api/v1/child-records/sprk_document (BffChildRecordDataverseClient.test.ts pins it).',
  },
];

/** A registry parse that finds fewer tables than this read the wrong text (the registry holds 26 today). */
const MIN_REGISTRY_TABLES = 20;

/** Tables the registry has always held: a parse that misses one of them is broken, whatever it returned. */
const KNOWN_REGISTRY_TABLES = [
  // Declared in RecordTableRules.Ip.cs: proves the partial declarations are read (spaarke-ip-module-r1 task 021).
  'sprk_ipright',
  'sprk_matter',
  'sprk_project',
  'sprk_workassignment',
  'sprk_event',
  'sprk_todo',
  'sprk_document',
];

/** Generous: a cold read of several thousand files on a developer machine has taken a minute. */
const SCAN_TIMEOUT_MS = 300_000;

const SKIPPED_DIRECTORIES = new Set([
  'node_modules',
  'dist',
  'out',
  'bin',
  'obj',
  '__tests__',
  '__mocks__',
  'test',
  'tests',
]);
const SOURCE_FILE = /\.(ts|tsx)$/;
const NON_PRODUCTION_FILE = /\.(test|spec)\.(ts|tsx)$|\.d\.ts$/;

export interface IScannedFile {
  /** Path as reported in a failure (relative to the repository `src/`, forward slashes, in the real scan). */
  path: string;
  text: string;
}

export interface IRegistryCreateHit {
  path: string;
  /** 1-based line of the call. */
  line: number;
  table: string;
}

/**
 * Pure: the text with every comment blanked (newlines kept, so line numbers hold). Reads strings, template literals and
 * regex-free source well enough for a scan: a `//` inside a string is not a comment.
 */
export function stripComments(text: string): string {
  let out = '';
  let i = 0;
  while (i < text.length) {
    const c = text[i];
    const next = text[i + 1];
    if (c === '/' && next === '/') {
      while (i < text.length && text[i] !== '\n') i++;
    } else if (c === '/' && next === '*') {
      i += 2;
      while (i < text.length && !(text[i] === '*' && text[i + 1] === '/')) {
        out += text[i] === '\n' ? '\n' : ' ';
        i++;
      }
      i += 2;
    } else if (c === "'" || c === '"' || c === '`') {
      out += c;
      i++;
      while (i < text.length && text[i] !== c) {
        if (text[i] === '\\') {
          out += text[i];
          i++;
        }
        if (i < text.length) {
          out += text[i];
          i++;
        }
      }
      if (i < text.length) {
        out += text[i];
        i++;
      }
    } else {
      out += c;
      i++;
    }
  }
  return out;
}

/** Pure: every `Table = "..."` entry of the registry's C# source (comments ignored), lower-case, de-duplicated, in order. */
export function parseRegistryTables(registrySource: string): string[] {
  const code = stripComments(registrySource);
  const tables: string[] = [];
  for (const m of code.matchAll(/\bTable\s*=\s*"([A-Za-z_][A-Za-z0-9_]*)"/g)) {
    const table = m[1].toLowerCase();
    if (!tables.includes(table)) tables.push(table);
  }
  return tables;
}

/**
 * A `createRecord(` call and its receiver. The receiver is the dotted expression before the call; a method named
 * `createRecordSomething`, or `createRecord` as a bare function, is not a hit.
 */
const CREATE_CALL =
  /(?<receiver>[A-Za-z_$][\w$]*(?:\s*(?:\?\.|\.|!\.)\s*[A-Za-z_$][\w$]*)*)\s*(?:\?\.|\.)\s*createRecord\s*\(\s*(?<arg>[^,)]*)/g;

/** The string a `createRecord` first argument names: a literal, or a same-file `const` bound to one; otherwise `undefined`. */
function tableOfArgument(arg: string, constants: ReadonlyMap<string, string>): string | undefined {
  const trimmed = arg.trim();
  const literal = /^(?:'([^'\\]*)'|"([^"\\]*)"|`([^`$\\]*)`)$/.exec(trimmed);
  if (literal) return (literal[1] ?? literal[2] ?? literal[3]).toLowerCase();
  const identifier = /^(?:this\.)?([A-Za-z_$][\w$]*)$/.exec(trimmed);
  return identifier ? constants.get(identifier[1])?.toLowerCase() : undefined;
}

/** `const NAME = 'literal'` / `static readonly NAME = 'literal'` / `readonly NAME = "literal"` bindings of one file. */
function stringConstants(code: string): Map<string, string> {
  const constants = new Map<string, string>();
  for (const m of code.matchAll(
    /\b(?:const|readonly)\s+([A-Za-z_$][\w$]*)\s*(?::\s*string\s*)?=\s*(?:'([^'\\]*)'|"([^"\\]*)")/g
  )) {
    constants.set(m[1], m[2] ?? m[3]);
  }
  return constants;
}

/** Pure: whether a source file is production code the scan reads (a test, a mock or a declaration file is not). */
export function isScannedPath(relativePath: string): boolean {
  const parts = relativePath.split('/');
  const dirs = parts.slice(0, -1);
  return (
    SOURCE_FILE.test(relativePath) &&
    !NON_PRODUCTION_FILE.test(relativePath) &&
    !dirs.some(d => d.startsWith('.') || SKIPPED_DIRECTORIES.has(d))
  );
}

/**
 * Pure: the calls that create a registry table straight through Dataverse, on any receiver, outside the BFF adapter and
 * outside `exceptions` (pass `[]` to see every call). A file that is not production code, and the adapter itself, are never
 * reported.
 */
export function findRegistryCreates(
  files: readonly IScannedFile[],
  registryTables: readonly string[],
  exceptions: readonly INamedException[] = NAMED_EXCEPTIONS
): IRegistryCreateHit[] {
  const registry = new Set(registryTables.map(t => t.toLowerCase()));
  const hits: IRegistryCreateHit[] = [];
  for (const file of files) {
    if (file.path === ALLOWED_ADAPTER || !isScannedPath(file.path)) continue;
    const code = stripComments(file.text);
    const constants = stringConstants(code);
    for (const m of code.matchAll(CREATE_CALL)) {
      const table = tableOfArgument(m.groups!.arg, constants);
      if (table === undefined || !registry.has(table)) continue;
      if (exceptions.some(e => e.path === file.path && e.tables.includes(table))) continue;
      hits.push({ path: file.path, line: code.slice(0, m.index).split('\n').length, table });
    }
  }
  return hits;
}

/** The repository's `src/` directory, resolved from this file; throws (never returns a wrong directory) if it is not it. */
export function resolveRepoSrc(fromDir: string = __dirname): string {
  // <repo>/src/client/shared/Spaarke.UI.Components/src/__tests__/architecture -> <repo>/src
  const repoSrc = path.resolve(fromDir, '..', '..', '..', '..', '..', '..');
  const marker = path.join(repoSrc, 'client', 'shared', 'Spaarke.UI.Components', 'package.json');
  if (path.basename(repoSrc) !== 'src' || !fs.existsSync(marker)) {
    throw new Error(
      `noClientRegistryCreate: expected the repository src/ at ${repoSrc} (containing ${marker}); ` +
        'the test file moved or the layout changed, so the scan would read the wrong tree. Fix the path, do not skip the guard.'
    );
  }
  return repoSrc;
}

/** Reads every source file under `root`, skipping build output, dependencies and dot-directories; symlinks are not followed. */
export function readSourceFiles(root: string): IScannedFile[] {
  const files: IScannedFile[] = [];
  const walk = (dir: string): void => {
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
      if (entry.isDirectory()) {
        if (entry.name.startsWith('.') || SKIPPED_DIRECTORIES.has(entry.name)) continue;
        walk(path.join(dir, entry.name));
      } else if (entry.isFile() && SOURCE_FILE.test(entry.name) && !NON_PRODUCTION_FILE.test(entry.name)) {
        const full = path.join(dir, entry.name);
        files.push({
          path: path.relative(root, full).split(path.sep).join('/'),
          text: fs.readFileSync(full, 'utf8'),
        });
      }
    }
  };
  walk(root);
  return files;
}

/** Fixtures: a registry as the parse returns it, so the controls do not depend on the real one. */
const FIXTURE_REGISTRY = ['sprk_matter', 'sprk_event', 'sprk_todo', 'sprk_document', 'contact'];

describe('noClientRegistryCreate (FR-27): no client creates a registry table outside the BFF adapter', () => {
  describe('controls: the registry parse', () => {
    it('must fire: every Table entry is read, in order, case folded, comments and repeats ignored', () => {
      const source = [
        'internal static partial class RecordTableRules {',
        '  new RecordTableRule { Table = "sprk_Memo", Kind = RecordTableKind.Child },',
        '  new RecordTableRule',
        '  {',
        '      Table = "sprk_matter",',
        '      Kind = RecordTableKind.Root,',
        '  },',
        '  // new RecordTableRule { Table = "sprk_commented", Kind = RecordTableKind.Child },',
        '  /* Table = "sprk_blockcommented" */',
        '  new RecordTableRule { Table = "sprk_matter", Kind = RecordTableKind.Root },',
        '}',
      ].join('\n');

      expect(parseRegistryTables(source)).toEqual(['sprk_memo', 'sprk_matter']);
    });

    it('must not fire: text with no Table entry parses to nothing', () => {
      expect(
        parseRegistryTables('public record PreWriteRow(string TableName);\nvar x = Tables["sprk_matter"];')
      ).toEqual([]);
    });
  });

  describe('controls: the create scan', () => {
    it('must fire: a registry table created through Xrm.WebApi, webApi, webAPI or a data service is reported with path, line and table', () => {
      const fixture: IScannedFile[] = [
        { path: 'solutions/A/src/a.ts', text: "await Xrm.WebApi.createRecord('sprk_matter', body);" },
        { path: 'solutions/A/src/b.tsx', text: 'const x = 1;\nawait webApi.createRecord("sprk_event", body);' },
        { path: 'solutions/A/src/c.ts', text: 'await context.webAPI.createRecord(`sprk_todo`, body);' },
        { path: 'solutions/A/src/d.ts', text: "await this.dataService.createRecord('sprk_document', body);" },
        { path: 'solutions/A/src/e.ts', text: "await this._dataService.createRecord('contact', body);" },
        {
          path: 'solutions/A/src/f.ts',
          text: "await (window as any).Xrm.WebApi.online.createRecord('sprk_matter', body);",
        },
      ];

      expect(findRegistryCreates(fixture, FIXTURE_REGISTRY)).toEqual([
        { path: 'solutions/A/src/a.ts', line: 1, table: 'sprk_matter' },
        { path: 'solutions/A/src/b.tsx', line: 2, table: 'sprk_event' },
        { path: 'solutions/A/src/c.ts', line: 1, table: 'sprk_todo' },
        { path: 'solutions/A/src/d.ts', line: 1, table: 'sprk_document' },
        { path: 'solutions/A/src/e.ts', line: 1, table: 'contact' },
        { path: 'solutions/A/src/f.ts', line: 1, table: 'sprk_matter' },
      ]);
    });

    it('must fire: the table named through a same-file const, an optional chain or a split call is still seen', () => {
      const fixture: IScannedFile[] = [
        {
          path: 'x/viaConst.ts',
          text: "const MATTER_TABLE = 'sprk_matter';\nexport const make = () => webApi.createRecord(MATTER_TABLE, {});",
        },
        {
          path: 'x/viaClassConst.ts',
          text: 'class S { private static readonly T = "sprk_event"; go() { return this.webApi.createRecord(this.T, {}); } }',
        },
        { path: 'x/chain.ts', text: "await ctx?.webAPI?.createRecord('sprk_todo', {});" },
        { path: 'x/split.ts', text: "await webApi\n  .createRecord(\n    'sprk_document',\n    {}\n  );" },
      ];

      expect(findRegistryCreates(fixture, FIXTURE_REGISTRY).map(h => `${h.path}:${h.table}`)).toEqual([
        'x/viaConst.ts:sprk_matter',
        'x/viaClassConst.ts:sprk_event',
        'x/chain.ts:sprk_todo',
        'x/split.ts:sprk_document',
      ]);
    });

    it('must not fire: the BFF adapter itself, tests, mocks and declaration files are never reported', () => {
      const call = "await webApi.createRecord('sprk_matter', body);";
      const fixture: IScannedFile[] = [
        { path: ALLOWED_ADAPTER, text: call },
        { path: 'client/x/src/__tests__/a.test.ts', text: call },
        { path: 'client/x/src/thing.test.tsx', text: call },
        { path: 'client/x/src/thing.spec.ts', text: call },
        { path: 'client/x/src/__mocks__/fake.ts', text: call },
        { path: 'client/x/test/helper.ts', text: call },
        { path: 'client/x/src/types.d.ts', text: call },
        { path: 'client/x/node_modules/pkg/index.ts', text: call },
      ];

      expect(findRegistryCreates(fixture, FIXTURE_REGISTRY)).toEqual([]);
    });

    it('must fire: any receiver is a hit, an injected client included', () => {
      const fixture: IScannedFile[] = [
        { path: 'a.ts', text: "await inner.createRecord('sprk_matter', body);" },
        { path: 'b.ts', text: "await this.dataverseClient.createRecord('sprk_document', payload);" },
        { path: 'c.ts', text: "await repo.client.createRecord('contact', {});" },
      ];

      expect(findRegistryCreates(fixture, FIXTURE_REGISTRY).map(h => `${h.path}:${h.table}`)).toEqual([
        'a.ts:sprk_matter',
        'b.ts:sprk_document',
        'c.ts:contact',
      ]);
    });

    it('must not fire: a named exception excuses its own table in its own file only', () => {
      const exception: INamedException = {
        path: 'client/x/src/Uploader.ts',
        tables: ['sprk_document'],
        reason: 'the client is wrapped',
      };
      const call = (table: string) => `await this.dataverseClient.createRecord('${table}', payload);`;
      const fixture: IScannedFile[] = [
        { path: 'client/x/src/Uploader.ts', text: call('sprk_document') },
        // The same file creating another registry table is still a hit, and so is the same call in another file.
        { path: 'client/x/src/Uploader.ts', text: call('sprk_matter') },
        { path: 'client/x/src/Other.ts', text: call('sprk_document') },
      ];

      expect(findRegistryCreates(fixture, FIXTURE_REGISTRY, [exception])).toEqual([
        { path: 'client/x/src/Uploader.ts', line: 1, table: 'sprk_matter' },
        { path: 'client/x/src/Other.ts', line: 1, table: 'sprk_document' },
      ]);
      // Without exceptions all three are seen: the exception hides a real hit, it does not make the scan blind to it.
      expect(findRegistryCreates(fixture, FIXTURE_REGISTRY, [])).toHaveLength(3);
    });

    it('must not fire: a table outside the registry, a variable table, a bare function and a comment are not reported', () => {
      const fixture: IScannedFile[] = [
        { path: 'a.ts', text: "await webApi.createRecord('sprk_userpreferences', body);" },
        { path: 'b.ts', text: 'await webApi.createRecord(entityName, body);' },
        { path: 'c.ts', text: "await createRecord('sprk_matter', body);" },
        {
          path: 'd.ts',
          text: "// await webApi.createRecord('sprk_matter', body);\n/* dataService.createRecord('sprk_event', {}) */",
        },
        { path: 'e.ts', text: "await createRecordViaBff(webApi, 'sprk_matter', body); log('sprk_matter');" },
        {
          path: 'f.ts',
          text: "await webApi.createRecordLater('sprk_matter', body); await webApi.createRecord(table.name, {});",
        },
        {
          path: 'g.ts',
          text: `const s = 'webApi.createRecord(\\'sprk_matter\\')'; const t = "// not a comment"; await webApi.createRecord('sprk_note', {});`,
        },
        { path: 'h.ts', text: "const T = 'sprk_other'; await webApi.createRecord(T, {});" },
      ];

      expect(findRegistryCreates(fixture, FIXTURE_REGISTRY)).toEqual([]);
    });

    it('must fire after a string that holds comment markers: a create on the next line is still read', () => {
      const fixture: IScannedFile[] = [
        {
          path: 'a.ts',
          text: "const url = 'https://example.test/x'; /* c */\nawait webApi.createRecord('sprk_matter', {});",
        },
      ];

      expect(findRegistryCreates(fixture, FIXTURE_REGISTRY)).toEqual([{ path: 'a.ts', line: 2, table: 'sprk_matter' }]);
    });

    it('reads only production paths', () => {
      expect(isScannedPath('client/a/src/x.ts')).toBe(true);
      expect(isScannedPath('solutions/a/src/x.tsx')).toBe(true);
      expect(isScannedPath('client/a/src/__tests__/x.ts')).toBe(false);
      expect(isScannedPath('client/a/test/x.ts')).toBe(false);
      expect(isScannedPath('client/a/src/x.test.ts')).toBe(false);
      expect(isScannedPath('client/a/src/x.d.ts')).toBe(false);
      expect(isScannedPath('client/a/.cache/x.ts')).toBe(false);
      expect(isScannedPath('client/a/src/x.js')).toBe(false);
    });
  });

  describe('the real tree', () => {
    // One walk for all tests; the first read of the tree can be slow on a cold file cache.
    let repoSrc = '';
    let files: IScannedFile[] = [];
    let registryTables: string[] = [];
    beforeAll(() => {
      repoSrc = resolveRepoSrc();
      files = readSourceFiles(repoSrc);
      registryTables = parseRegistryTables(readRegistrySource(repoSrc));
    }, SCAN_TIMEOUT_MS);

    it('resolves the repository src/ and fails loudly when it cannot', () => {
      expect(path.basename(resolveRepoSrc())).toBe('src');
      expect(() => resolveRepoSrc(path.join(__dirname, '..'))).toThrow(/expected the repository src\//);
    });

    it('reads the registry from its source and finds the known tables (a guard with no tables must not pass)', () => {
      expect(registryTables.length).toBeGreaterThanOrEqual(MIN_REGISTRY_TABLES);
      for (const known of KNOWN_REGISTRY_TABLES) expect(registryTables).toContain(known);
    });

    it('scans a real number of files, and the BFF adapter is among them (a guard that scans nothing must not pass)', () => {
      expect(files.length).toBeGreaterThanOrEqual(MIN_FILES);
      expect(files.some(f => f.path === ALLOWED_ADAPTER)).toBe(true);
    });

    it('sees the one real call a named exception excuses, so the scan is proven on real code and no exception is stale', () => {
      const everyCall = findRegistryCreates(files, registryTables, []);

      for (const exception of NAMED_EXCEPTIONS) {
        expect(exception.reason.length).toBeGreaterThan(40);
        for (const table of exception.tables) {
          expect(everyCall).toContainEqual(expect.objectContaining({ path: exception.path, table }));
        }
      }
      // Every unexcused call is covered by an exception: nothing else is hiding behind the empty list.
      const uncovered = everyCall.filter(
        h => !NAMED_EXCEPTIONS.some(e => e.path === h.path && e.tables.includes(h.table))
      );
      expect(uncovered).toEqual([]);
    });

    it('finds no direct create of a registry table anywhere under src/ outside the BFF adapter and the named exceptions', () => {
      const hits = findRegistryCreates(files, registryTables);

      const message =
        'A client creates a record of a registry table straight through Dataverse (field-mapping-server-write-path-r1 task 061, ' +
        'FR-27). The BFF record-creation service decides the owner, applies field mapping and stamps the filing; a direct create ' +
        `skips all of it. Direct creates found in:\n${hits.map(h => `  src/${h.path}:${h.line} (${h.table})`).join('\n')}\n` +
        'Create through the BFF instead (createRecordViaBffWithWarnings in bffChildWriteAdapter.ts, with the host record as the ' +
        'mapping source). Do not add an exception to make a build green.';
      if (hits.length > 0) throw new Error(message);
      expect(hits).toEqual([]);
    });
  });
});
