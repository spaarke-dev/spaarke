/**
 * Orphaned-test guard (GitHub #3927): a tracked `*.test|spec.ts(x)` under src/solutions/** or src/client/**
 * that no Jest/Vitest config will ever pick up is a test nobody runs, locally or in CI.
 *
 * A test file is COVERED when at least one config's rules select it:
 *   Jest   - inside one of `roots`, matches `testMatch`, and no `testPathIgnorePatterns` regex hits it
 *            (defaults: roots [<rootDir>], Jest's default testMatch, ignore ['/node_modules/']).
 *   Vitest - relative to the config's folder, matches `test.include` and not `test.exclude`
 *            (defaults: Vitest's include pattern, exclude node_modules / dist).
 * Files under node_modules or dist are never candidates.
 *
 * HOW CONFIGS ARE READ. Configs are NOT import()ed: that needs every solution's dependencies installed (and a
 * TypeScript loader for jest.config.ts), and this check must run in the client-lint CI job, which installs
 * only the lint toolchain and package types. Instead a small tokenizer (comments and strings aware) reads the
 * handful of literal fields above. It FAILS CLOSED: a config whose relevant field is not a plain array of string
 * literals (a spread, a variable, a template with `${}`), or that uses `testRegex` / `rootDir` / `projects` /
 * Vitest `root` / `workspace`, is reported as "cannot read config" and fails the run, so a clever config can
 * never silently hide an orphan. Fix by simplifying the config or teaching this module the new form.
 *
 * Pure functions take file lists and config sources, so the controls below run on synthetic input.
 */
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";

const TEST_FILE = /\.(?:test|spec)\.tsx?$/;
const SCOPES = ["src/solutions", "src/client"];
const FAKE_ROOT = "/repo"; // jest patterns are matched against absolute paths; a fixed fake root keeps results machine-independent

/* ------------------------------------------------------------------ glob -> RegExp */

const escapeRe = (c) => c.replace(/[.*+?^${}()|[\]\\/]/g, "\\$&");

/** Index of the bracket that closes the one at `open` (nesting-aware), or throws. */
function closer(g, open, a, b) {
  let depth = 0;
  for (let i = open; i < g.length; i++) {
    if (g[i] === a) depth++;
    else if (g[i] === b && --depth === 0) return i;
  }
  throw new Error(`unbalanced '${a}' in glob "${g}"`);
}

/** Split on `sep` at nesting depth 0 (brackets, braces, parens). */
function splitTop(s, sep) {
  const parts = [];
  let depth = 0;
  let cur = "";
  for (const c of s) {
    if ("({[".includes(c)) depth++;
    else if (")}]".includes(c)) depth--;
    if (c === sep && depth === 0) {
      parts.push(cur);
      cur = "";
    } else cur += c;
  }
  parts.push(cur);
  return parts;
}

function conv(g) {
  let out = "";
  let i = 0;
  while (i < g.length) {
    const c = g[i];
    if ("?+*@!".includes(c) && g[i + 1] === "(") {
      if (c === "!") throw new Error(`negated extglob !(...) is not supported: "${g}"`);
      const end = closer(g, i + 1, "(", ")");
      const inner = splitTop(g.slice(i + 2, end), "|").map(conv).join("|");
      out += `(?:${inner})${{ "?": "?", "+": "+", "*": "*", "@": "" }[c]}`;
      i = end + 1;
    } else if (c === "*") {
      let j = i;
      while (g[j] === "*") j++;
      if (j - i > 1) {
        if (g[j] === "/") {
          out += "(?:[^/]*/)*"; // `**/` : zero or more directories (an empty segment lets it eat the leading `/` of an absolute path)
          i = j + 1;
        } else {
          out += ".*";
          i = j;
        }
      } else {
        out += "[^/]*";
        i = j;
      }
    } else if (c === "?") {
      out += "[^/]";
      i++;
    } else if (c === "[") {
      const end = g.indexOf("]", i + 2);
      if (end < 0) throw new Error(`unbalanced '[' in glob "${g}"`);
      let cls = g.slice(i + 1, end);
      if (cls[0] === "!") cls = "^" + cls.slice(1);
      out += `[${cls}]`;
      i = end + 1;
    } else if (c === "{") {
      const end = closer(g, i, "{", "}");
      out += `(?:${splitTop(g.slice(i + 1, end), ",").map(conv).join("|")})`;
      i = end + 1;
    } else {
      out += escapeRe(c);
      i++;
    }
  }
  return out;
}

const globCache = new Map();

/** Compile a micromatch-style glob (the subset Jest/Vitest configs use; dotfiles match) to an anchored RegExp. */
export function globToRegExp(glob) {
  let re = globCache.get(glob);
  if (!re) {
    re = new RegExp(`^${conv(glob)}$`);
    globCache.set(glob, re);
  }
  return re;
}

/* ------------------------------------------------------------------ config reading */

/** Thrown for a config form this reader will not guess at. */
class Unsupported extends Error {}

/**
 * Tokenize JS/TS config source: strings (value kept, unescaped), identifiers, single punctuation chars.
 * Comments are dropped. A template literal with `${` is an unsupported token.
 */
export function tokenize(src) {
  const toks = [];
  let i = 0;
  const n = src.length;
  while (i < n) {
    const c = src[i];
    if (/\s/.test(c)) i++;
    else if (c === "/" && src[i + 1] === "/") {
      while (i < n && src[i] !== "\n") i++;
    } else if (c === "/" && src[i + 1] === "*") {
      const end = src.indexOf("*/", i + 2);
      i = end < 0 ? n : end + 2;
    } else if (c === "'" || c === '"' || c === "`") {
      let v = "";
      let j = i + 1;
      let dynamic = false;
      while (j < n && src[j] !== c) {
        if (src[j] === "\\") {
          const e = src[j + 1];
          v += e === "n" ? "\n" : e === "t" ? "\t" : e; // `\\` -> `\`, `\'` -> `'`
          j += 2;
        } else {
          if (c === "`" && src[j] === "$" && src[j + 1] === "{") dynamic = true;
          v += src[j++];
        }
      }
      toks.push(dynamic ? { t: "dyn" } : { t: "str", v });
      i = j + 1;
    } else if (/[A-Za-z_$]/.test(c)) {
      let j = i + 1;
      while (j < n && /[\w$]/.test(src[j])) j++;
      toks.push({ t: "id", v: src.slice(i, j) });
      i = j;
    } else if (/[0-9]/.test(c)) {
      let j = i + 1;
      while (j < n && /[\w.]/.test(src[j])) j++;
      toks.push({ t: "num", v: src.slice(i, j) });
      i = j;
    } else {
      toks.push({ t: "p", v: c });
      i++;
    }
  }
  return toks;
}

const isP = (tok, v) => tok?.t === "p" && tok.v === v;

/** Index of the matching close for the open bracket at `open`. */
function matchTok(toks, open) {
  const o = toks[open].v;
  const cl = { "{": "}", "[": "]", "(": ")" }[o];
  let depth = 0;
  for (let i = open; i < toks.length; i++) {
    if (toks[i].t !== "p") continue;
    if (toks[i].v === o) depth++;
    else if (toks[i].v === cl && --depth === 0) return i;
  }
  throw new Unsupported("unbalanced brackets");
}

/** Depth-1 properties of the object literal opening at `open`: Map(key -> token slice). Spread => Unsupported. */
function objectProps(toks, open) {
  const end = matchTok(toks, open);
  const props = new Map();
  let i = open + 1;
  while (i < end) {
    if (isP(toks[i], ".") && isP(toks[i + 1], ".") && isP(toks[i + 2], ".")) throw new Unsupported("spread (...) in config object");
    const key = toks[i];
    if ((key.t === "id" || key.t === "str") && isP(toks[i + 1], ":")) {
      let j = i + 2;
      const start = j;
      while (j < end && !isP(toks[j], ",")) {
        if (toks[j].t === "p" && "{[(".includes(toks[j].v)) j = matchTok(toks, j);
        j++;
      }
      props.set(key.v, toks.slice(start, j));
      i = j + 1;
    } else {
      // shorthand property, method, or anything else at depth 1: skip to the next comma
      let j = i;
      while (j < end && !isP(toks[j], ",")) {
        if (toks[j].t === "p" && "{[(".includes(toks[j].v)) j = matchTok(toks, j);
        j++;
      }
      if (key.t === "id") props.set(key.v, null); // shorthand/method: present but not a literal
      i = j + 1;
    }
  }
  return props;
}

/** A value slice `[ 'a', "b" ]` -> ['a','b']; anything else throws Unsupported naming the field. */
function stringArray(field, slice) {
  if (!slice || !isP(slice[0], "[") || !isP(slice[slice.length - 1], "]")) throw new Unsupported(`${field} is not an array literal`);
  const out = [];
  for (let k = 1; k < slice.length - 1; k++) {
    const t = slice[k];
    if (t.t === "str") out.push(t.v);
    else if (!isP(t, ",")) throw new Unsupported(`${field} holds something other than string literals`);
  }
  return out;
}

const JEST_REJECT = ["testRegex", "rootDir", "projects"];
const JEST_SIGNAL = ["testEnvironment", "preset", "roots", "testMatch", "transform", "moduleNameMapper"];

/** Read the coverage-relevant fields of a jest.config.{js,cjs,ts}. */
export function parseJestConfig(src) {
  const toks = tokenize(src);
  // Every depth-0 object is read. Fail closed unless exactly one of them looks like a Jest config and none is unreadable:
  // with `const base = { testEnvironment }; module.exports = { ...base, testMatch }` the first object alone would look
  // like a config with Jest's default testMatch, and the real (narrower) testMatch would be missed (#3927 review).
  const candidates = [];
  for (let i = 0; i < toks.length; i++) {
    if (toks[i].t !== "p") continue;
    if (toks[i].v === "{") {
      const p = objectProps(toks, i); // Unsupported (spread, ...) propagates: an unreadable object makes the config unreadable
      if (JEST_SIGNAL.some((k) => p.has(k))) candidates.push(p);
      i = matchTok(toks, i);
    } else if ("([".includes(toks[i].v)) i = matchTok(toks, i);
  }
  if (candidates.length === 0) throw new Unsupported("no recognisable Jest config object");
  if (candidates.length > 1) throw new Unsupported("more than one object looks like a Jest config");
  const props = candidates[0];
  for (const k of JEST_REJECT) if (props.has(k)) throw new Unsupported(`uses ${k}`);
  const arr = (k) => (props.has(k) ? stringArray(k, props.get(k)) : null);
  const config = {
    kind: "jest",
    roots: arr("roots") ?? ["<rootDir>"],
    testMatch: arr("testMatch") ?? ["**/__tests__/**/*.[jt]s?(x)", "**/?(*.)+(spec|test).[jt]s?(x)"],
    ignore: arr("testPathIgnorePatterns") ?? ["/node_modules/"],
  };
  validate(config);
  return config;
}

/** Compile every glob / regex once at read time, so a form this module cannot handle is "unreadable", not a crash later. */
function validate(config) {
  try {
    const globs = config.kind === "vitest" ? [...config.include, ...config.exclude] : config.testMatch.map((g) => g.replace(/^!/, ""));
    for (const g of globs) globToRegExp(g.replaceAll("<rootDir>", "/x"));
    for (const p of config.ignore ?? []) new RegExp(p.replaceAll("<rootDir>", "/x"));
  } catch (e) {
    throw new Unsupported(`cannot interpret a pattern: ${e.message}`);
  }
}

/** Read the coverage-relevant fields of a vitest.config.{ts,js,mts}. */
export function parseVitestConfig(src) {
  const toks = tokenize(src);
  for (let i = 0; i < toks.length; i++) {
    const t = toks[i];
    if (t.t === "id" && (t.v === "root" || t.v === "workspace" || t.v === "projects") && isP(toks[i + 1], ":")) throw new Unsupported(`uses ${t.v}`);
  }
  // Fail closed whenever the test block is not one inline object literal: `test: someVar`, two `test:` keys (one nested
  // elsewhere), or a merged config whose test block lives in the other file would otherwise fall back to Vitest's
  // wide default include and report the whole package as covered (#3927 review).
  const testKeys = [];
  for (let i = 0; i < toks.length - 1; i++) if (toks[i].t === "id" && toks[i].v === "test" && isP(toks[i + 1], ":")) testKeys.push(i);
  const merges = toks.some((t) => t.t === "id" && t.v === "mergeConfig");
  if (testKeys.length > 1) throw new Unsupported("more than one `test:` key");
  let props = new Map();
  if (testKeys.length === 1) {
    if (!isP(toks[testKeys[0] + 2], "{")) throw new Unsupported("test is not an inline object literal");
    props = objectProps(toks, testKeys[0] + 2);
  } else if (merges) throw new Unsupported("mergeConfig without an inline test block (the merged config's test settings cannot be read)");
  if (props.has("dir")) throw new Unsupported("uses test.dir");
  if (merges && !props.has("include")) throw new Unsupported("mergeConfig without an explicit test.include");
  const arr = (k) => (props.has(k) ? stringArray(`test.${k}`, props.get(k)) : null);
  const config = {
    kind: "vitest",
    include: arr("include") ?? ["**/*.{test,spec}.?(c|m)[jt]s?(x)"],
    exclude: arr("exclude") ?? ["**/node_modules/**", "**/dist/**"],
  };
  validate(config);
  return config;
}

/* ------------------------------------------------------------------ coverage */

/** Does `config` (read from `configPath`) make a runner pick up the repo-relative file `rel`? */
export function isCovered(config, configPath, rel) {
  const cfgDir = path.posix.dirname(configPath);
  const rootDir = path.posix.join(FAKE_ROOT, cfgDir === "." ? "" : cfgDir);
  const abs = `${FAKE_ROOT}/${rel}`;
  if (config.kind === "vitest") {
    const relToCfg = path.posix.relative(rootDir, abs);
    if (relToCfg.startsWith("..")) return false;
    return config.include.some((g) => globToRegExp(g).test(relToCfg)) && !config.exclude.some((g) => globToRegExp(g).test(relToCfg));
  }
  const sub = (s) => s.replaceAll("<rootDir>", rootDir);
  const inRoot = config.roots.some((r) => {
    const root = path.posix.resolve(rootDir, sub(r));
    return abs === root || abs.startsWith(root + "/");
  });
  if (!inRoot) return false;
  const positive = config.testMatch.filter((g) => !g.startsWith("!"));
  const negative = config.testMatch.filter((g) => g.startsWith("!")).map((g) => g.slice(1));
  if (!positive.some((g) => globToRegExp(sub(g)).test(abs))) return false;
  if (negative.some((g) => globToRegExp(sub(g)).test(abs))) return false;
  return !config.ignore.some((p) => new RegExp(sub(p)).test(abs));
}

/** A tracked test file the guard considers: *.test|spec.ts(x) under the scopes, never in node_modules / dist. */
export function isCandidate(rel) {
  return TEST_FILE.test(rel) && SCOPES.some((s) => rel.startsWith(s + "/")) && !rel.split("/").some((seg) => seg === "node_modules" || seg === "dist");
}

/**
 * @param files   repo-relative posix paths (tracked and untracked-not-ignored)
 * @param readCfg (repoRelPath) => source text of a config file
 * @returns {{ orphans: string[], unreadable: {config: string, reason: string}[], tests: number, configs: number }}
 */
export function findOrphans(files, readCfg) {
  const tests = files.filter(isCandidate);
  const cfgPaths = files.filter((f) => SCOPES.some((s) => f.startsWith(s + "/")) && /(^|\/)(?:jest|vitest)\.config\.[^/]+$/.test(f) && !f.split("/").includes("node_modules"));
  const configs = [];
  const unreadable = [];
  for (const p of cfgPaths) {
    try {
      const src = readCfg(p);
      configs.push({ path: p, config: path.posix.basename(p).startsWith("vitest.") ? parseVitestConfig(src) : parseJestConfig(src) });
    } catch (e) {
      if (!(e instanceof Unsupported)) throw e;
      unreadable.push({ config: p, reason: e.message });
    }
  }
  const orphans = tests.filter((t) => !configs.some((c) => isCovered(c.config, c.path, t))).sort();
  return { orphans, unreadable, tests: tests.length, configs: cfgPaths.length };
}

/* ------------------------------------------------------------------ repo scan + CLI */

export function scanRepo(repoRoot) {
  const out = execFileSync("git", ["ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", ...SCOPES], {
    cwd: repoRoot,
    maxBuffer: 1 << 28,
  }).toString();
  // `--cached` still lists a file deleted in the working tree; drop those so a pending `git rm` does not count.
  const files = out.split("\0").filter((f) => f && fs.existsSync(path.join(repoRoot, f)));
  return findOrphans(files, (p) => fs.readFileSync(path.join(repoRoot, p), "utf8"));
}

/** Print the scan result; returns the process exit code (0 clean, 1 orphan or unreadable config). */
export function runOrphanScan(repoRoot) {
  const started = Date.now();
  const r = scanRepo(repoRoot);
  for (const o of r.orphans) console.error(`ORPHANED TEST (no Jest/Vitest config selects it): ${o}`);
  for (const u of r.unreadable) console.error(`UNREADABLE CONFIG ${u.config}: ${u.reason}`);
  const bad = r.orphans.length + r.unreadable.length;
  console.log(
    `orphaned-tests: ${r.tests} test files, ${r.configs} configs, ${r.orphans.length} orphan(s), ${r.unreadable.length} unreadable config(s) (${((Date.now() - started) / 1000).toFixed(1)}s)`,
  );
  if (bad) {
    console.error(
      "\norphaned-tests FAILED: a test file no runner executes. Move it where a config's roots + testMatch select it (usually an __tests__ folder),\n" +
        "or give its package a runner AND wire that runner into CI. For an UNREADABLE CONFIG, simplify the config's roots/testMatch/testPathIgnorePatterns\n" +
        "(Vitest test.include/test.exclude) to plain string-array literals, or extend scripts/quality/client-lint/orphaned-tests.mjs.",
    );
  }
  return bad ? 1 : 0;
}

/* ------------------------------------------------------------------ controls */

const JEST_SRC = (extra = "") => `
/** header comment mentioning testMatch: ['nope'] must not confuse the reader */
module.exports = {
  preset: 'ts-jest',
  roots: ['<rootDir>/src'],
  testMatch: ['**/__tests__/**/*.test.ts', '**/__tests__/**/*.test.tsx'],${extra}
  moduleNameMapper: { '^a$': '<rootDir>/a' },
};`;

/**
 * Must-fire / must-not-fire controls on synthetic configs and file lists. Returns the number of failures.
 * Each case names the file, whether it MUST be reported, and (in the label) why.
 */
export function runControls() {
  const cfgs = {
    // Jest, __tests__-only testMatch, roots src/, ignore /out/ besides node_modules
    "src/client/shared/Pkg/jest.config.js": JEST_SRC("\n  testPathIgnorePatterns: ['/node_modules/', '/out/'],"),
    // Jest, `.ts` config with a typed const, braces + default roots/ignore, <rootDir>-anchored testMatch
    "src/solutions/Ts/jest.config.ts": `import type { Config } from 'jest';\nconst config: Config = {\n  testMatch: ['<rootDir>/src/**/*.test.{ts,tsx}'],\n};\nexport default config;\n`,
    // Jest, no testMatch/roots at all: Jest defaults
    "src/solutions/Dflt/jest.config.cjs": "module.exports = { preset: 'ts-jest' };\n",
    // Jest, roots reaching a sibling folder (the widgets pattern)
    "src/client/widgets/W/jest.config.cjs": "module.exports = { roots: ['<rootDir>/src', '<rootDir>/../shared'], testMatch: ['**/__tests__/**/*.test.ts'] };\n",
    // Vitest, merged config with include
    "src/client/app/vitest.config.ts": "export default mergeConfig(base, defineConfig({ test: { include: ['tests/**/*.test.{ts,tsx}'], coverage: { include: ['src/**'] } } }));\n",
    // Unreadable on purpose: spread
    "src/solutions/Spread/jest.config.js": "module.exports = { ...base, roots: ['<rootDir>/src'] };\n",
    // Unreadable on purpose: testMatch from a variable
    "src/solutions/Var/jest.config.js": "const m = ['**/*.test.ts'];\nmodule.exports = { testMatch: m };\n",
    // Jest, negated testMatch entry
    "src/solutions/Neg/jest.config.js": "module.exports = { testMatch: ['**/*.test.ts', '!**/legacy/**'] };\n",
    // Vitest with an exclude
    "src/client/vx/vitest.config.ts": "export default defineConfig({ test: { include: ['src/**/*.test.ts'], exclude: ['src/legacy/**'] } });\n",
    // Vitest with Vitest's default include (relative to the config's folder only)
    "src/client/vd/vitest.config.ts": "export default defineConfig({ test: { environment: 'jsdom' } });\n",
    // Unreadable on purpose: a base object with signal keys plus a spread into the exported object
    "src/solutions/Base/jest.config.js": "const base = { testEnvironment: 'jsdom' };\nmodule.exports = { ...base, testMatch: ['**/__tests__/**/*.test.ts'] };\n",
    // Unreadable on purpose: two objects that each look like a Jest config
    "src/solutions/Two/jest.config.js": "const a = { preset: 'ts-jest' };\nconst b = { testMatch: ['**/__tests__/**/*.test.ts'] };\nmodule.exports = b;\n",
    // Unreadable on purpose: Vitest test block from a variable
    "src/client/vvar/vitest.config.ts": "const t = { include: ['x/**'] };\nexport default defineConfig({ test: t });\n",
    // Unreadable on purpose: Vitest merging another config with no inline test block
    "src/client/vmerge/vitest.config.ts": "export default mergeConfig(viteConfig, defineConfig({}));\n",
    // Unreadable on purpose: Vitest test.dir
    "src/client/vdir/vitest.config.ts": "export default defineConfig({ test: { dir: 'src' } });\n",
  };
  const cases = [
    // [path, mustFire, why]
    ["src/client/shared/Pkg/src/Comp.test.tsx", true, "outside __tests__ for an __tests__-only testMatch"],
    ["src/client/shared/Pkg/test/Comp.test.ts", true, "outside the config's roots"],
    ["src/client/shared/Pkg/src/__tests__/out/Comp.test.ts", true, "hit by testPathIgnorePatterns"],
    ["src/client/shared/Pkg/src/__tests__/Comp.test.tsx", false, "inside __tests__, inside roots"],
    ["src/client/shared/Pkg/src/a/b/__tests__/Deep.test.ts", false, "nested __tests__"],
    ["src/client/shared/NoCfg/src/__tests__/Lonely.test.ts", true, "package without any runner config"],
    ["src/solutions/Ts/src/anywhere/Foo.test.tsx", false, "brace testMatch, <rootDir>-anchored"],
    ["src/solutions/Ts/other/Foo.test.ts", true, "outside <rootDir>/src"],
    ["src/solutions/Dflt/lib/thing.spec.ts", false, "Jest default testMatch accepts *.spec.ts anywhere"],
    ["src/solutions/Dflt/lib/not-a-test.ts", false, "not a test file name (never a candidate)"],
    ["src/client/widgets/W/src/__tests__/a.test.ts", false, "widget roots: own src"],
    ["src/client/widgets/shared/__tests__/b.test.ts", false, "covered through a sibling-folder root"],
    ["src/client/widgets/shared/c.test.ts", true, "sibling root but not in __tests__"],
    ["src/client/app/tests/a.test.tsx", false, "vitest include"],
    ["src/client/app/src/b.test.ts", true, "vitest: outside include (coverage.include must not leak in)"],
    ["src/client/shared/Pkg/node_modules/dep/x.test.ts", false, "node_modules is never a candidate"],
    ["src/client/shared/Pkg/dist/y.test.ts", false, "dist is never a candidate"],
    ["src/other/z.test.ts", false, "outside src/solutions and src/client"],
    ["src/solutions/Neg/legacy/a.test.ts", true, "excluded by a negated testMatch entry"],
    ["src/solutions/Neg/src/a.test.ts", false, "positive testMatch, not negated"],
    ["src/client/vx/src/legacy/a.test.ts", true, "vitest: hit by test.exclude"],
    ["src/client/vx/src/a.test.ts", false, "vitest: include, not excluded"],
    ["src/client/vd/src/deep/a.spec.tsx", false, "vitest default include"],
    ["src/client/vdsibling/a.test.ts", true, "vitest default include does not reach outside the config's folder"],
  ];
  const files = [...new Set([...Object.keys(cfgs), ...cases.map((c) => c[0])])];
  const r = findOrphans(files, (p) => cfgs[p]);
  const fired = new Set(r.orphans);
  let bad = 0;
  let mustFire = 0;
  let mustNot = 0;
  for (const [file, expectFire, why] of cases) {
    if (expectFire) mustFire++;
    else mustNot++;
    if (fired.has(file) !== expectFire) {
      console.error(`FAIL orphaned-tests: ${file} must ${expectFire ? "FIRE" : "be SILENT"} (${why}) but ${fired.has(file) ? "fired" : "was silent"}`);
      bad++;
    }
  }
  const unreadable = r.unreadable.map((u) => u.config).sort();
  const wantUnreadable = [
    "src/client/vdir/vitest.config.ts",
    "src/client/vmerge/vitest.config.ts",
    "src/client/vvar/vitest.config.ts",
    "src/solutions/Base/jest.config.js",
    "src/solutions/Spread/jest.config.js",
    "src/solutions/Two/jest.config.js",
    "src/solutions/Var/jest.config.js",
  ];
  mustFire += wantUnreadable.length;
  if (JSON.stringify(unreadable) !== JSON.stringify(wantUnreadable)) {
    console.error(`FAIL orphaned-tests: unreadable configs ${JSON.stringify(unreadable)} != expected ${JSON.stringify(wantUnreadable)} (a spread, a variable, two candidate objects or an unreadable Vitest test block must fail closed)`);
    bad++;
  }
  // Glob engine: the forms the configs and Jest's own defaults use.
  const globCases = [
    ["**/__tests__/**/*.[jt]s?(x)", "/repo/p/src/__tests__/a.ts", true],
    ["**/__tests__/**/*.[jt]s?(x)", "/repo/p/src/__tests__/a.tsx", true],
    ["**/__tests__/**/*.[jt]s?(x)", "/repo/p/src/a.ts", false],
    ["**/?(*.)+(spec|test).[jt]s?(x)", "/repo/p/src/a.test.ts", true],
    ["**/?(*.)+(spec|test).[jt]s?(x)", "/repo/p/src/test.ts", true],
    ["**/?(*.)+(spec|test).[jt]s?(x)", "/repo/p/src/a.tester.ts", false],
    ["**/*.test.{ts,tsx}", "/repo/p/a.test.tsx", true],
    ["**/*.test.{ts,tsx}", "/repo/p/a.test.js", false],
    ["tests/**/*.test.ts", "tests/a.test.ts", true],
    ["tests/**/*.test.ts", "tests/x/y/a.test.ts", true],
    ["tests/**/*.test.ts", "src/tests/a.test.ts", false],
    ["**/*.test.ts", "a.test.ts", true],
  ];
  for (const [g, s, want] of globCases) {
    mustFire += want ? 1 : 0;
    mustNot += want ? 0 : 1;
    if (globToRegExp(g).test(s) !== want) {
      console.error(`FAIL orphaned-tests glob: "${g}" vs "${s}" should ${want ? "match" : "not match"}`);
      bad++;
    }
  }
  console.log(`orphaned-tests controls: ${mustFire} must-fire, ${mustNot} must-not-fire, ${bad} failure(s)`);
  return bad;
}
