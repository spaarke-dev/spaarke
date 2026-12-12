/**
 * @jest-environment node
 *
 * Source guard for the widget's isolation rules (task 030; spec FR-12, ADR-021): it declares no network origin, holds no token, stores
 * no theme, and uses semantic tokens only. The widget talks to the server only through `callServerTool`, so a fetch, XHR, socket or
 * beacon anywhere in its source is a defect. This file scans the widget's own `src/` only, which holds thin re-exports of the shared widget
 * code (`src/mcp/*.ts`), not the shared code itself: the real fetch shim and transport live in `../shared/mcp/` and are scanned (with the
 * same patterns, over every widget) by `shared/mcp/__tests__/widgetMcpTransport.test.ts`. `npm run build` runs both files, so PR CI runs both.
 * Must-fire controls prove each pattern matches what it is meant to catch.
 */
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';

const SRC = resolve(__dirname, '..');

function sourceFiles(dir: string): string[] {
  return readdirSync(dir).flatMap(name => {
    const full = join(dir, name);
    if (statSync(full).isDirectory()) return name === '__tests__' ? [] : sourceFiles(full);
    return /\.(ts|tsx)$/.test(name) ? [full] : [];
  });
}

/** Source without comments, so prose that names a forbidden API does not trip the guard. */
function code(file: string): string {
  return readFileSync(file, 'utf8')
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/(^|[^:])\/\/.*$/gm, '$1');
}

const NETWORK =
  /(?<![\w.])fetch\s*\(|\b(?:window|globalThis|self)\.fetch\b|XMLHttpRequest|\bEventSource\b|\bWebSocket\b|sendBeacon/;
const TOKEN = /Authorization|\bBearer\b|access_?token|id_?token|acquireToken|getToken|\bmsal\b|document\.cookie/i;
const STORAGE = /localStorage|sessionStorage|indexedDB|document\.cookie/;
const PAGE_THEME = /detectDarkModeFromNavbar|matchMedia|prefers-color-scheme/;
const RAW_COLOUR = /#[0-9a-fA-F]{3,8}\b|\brgba?\(|\bhsla?\(/;

/**
 * The built page, which also holds the shared library's code (a source scan cannot see it). The page uses NO browser storage at all
 * (ISS-013: the shared lane panel's open state is component state, nothing is remembered), so any localStorage, sessionStorage,
 * indexedDB, Cache Storage or cookie use anywhere in the built file fails.
 */
const BUILT = resolve(__dirname, '../../dist/index.html');
const ANY_STORAGE = /localStorage|sessionStorage|indexedDB|openDatabase|document\.cookie|\bcaches\b/;

/** Every browser-storage use in the built source, with a little context; empty means none. */
function storageUse(built: string): string[] {
  return [...built.matchAll(new RegExp(ANY_STORAGE.source, 'g'))].map(m =>
    built.slice(Math.max(0, m.index! - 30), m.index! + 60)
  );
}

const files = sourceFiles(SRC);
const label = (f: string) => relative(SRC, f).replace(/\\/g, '/');

describe('widget source surface', () => {
  it('scans the real source files (not an empty set)', () => {
    const names = files.map(label);
    expect(names).toEqual(
      expect.arrayContaining([
        'main.tsx',
        'App.tsx',
        'mcp/mcpFetch.ts',
        'mcp/mcpHost.ts',
        'theme/hostTheme.ts',
        'lane/DecideLane.tsx',
        'lane/decideLaneFetch.ts',
        'lane/billingLinkOut.ts',
        'wizard/WizardDialog.tsx',
        'wizard/wizardFetch.ts',
        'wizard/wizardItems.ts',
        'wizard/lookupTypeAhead.ts',
      ])
    );
  });

  it('calls fetch, XMLHttpRequest, sockets or beacons nowhere in this widget src/ (the shared shim and transport are scanned by widgetMcpTransport.test.ts)', () => {
    expect(files.filter(f => NETWORK.test(code(f))).map(label)).toEqual([]);
  });

  it('reads or stores no token or credential', () => {
    expect(files.filter(f => TOKEN.test(code(f))).map(label)).toEqual([]);
  });

  it('uses no browser storage (the theme is never stored)', () => {
    expect(files.filter(f => STORAGE.test(code(f))).map(label)).toEqual([]);
  });

  // dist/ exists after `npm run build`. The build script runs this file as its last step (npm_lifecycle_event=build), and
  // there a missing dist/ fails instead of skipping, so the scan cannot pass vacuously in CI's build-only jobs.
  const built = existsSync(BUILT) || process.env.npm_lifecycle_event === 'build' ? it : it.skip;
  built('the built page uses no browser storage at all (the lane list is cards only and remembers nothing)', () => {
    const html = readFileSync(BUILT, 'utf8');
    expect(html.length).toBeGreaterThan(100000); // the guard is looking at the real built page, not an empty file
    expect(html).not.toContain('spaarke.worklist.laneOpen'); // the retired lane-open key is gone
    expect(storageUse(html)).toEqual([]);
  });

  it('takes the theme from the host context only (ADR-021)', () => {
    expect(files.filter(f => PAGE_THEME.test(code(f))).map(label)).toEqual([]);
  });

  it('writes no hex, rgb or hsl colour (Fluent v9 semantic tokens only, ADR-021)', () => {
    expect(files.filter(f => RAW_COLOUR.test(code(f))).map(label)).toEqual([]);
  });
});

describe('built-file storage guard controls', () => {
  // Must-fire: each kind of storage use is found, in minified shapes as the build writes them.
  it.each([
    ['localStorage read', 'const e=window.localStorage.getItem(Fx);return e'],
    ['localStorage write', 'try{localStorage.setItem("theme","dark")}catch{}'],
    [
      'the retired lane-open hook',
      'const Fx="spaarke.worklist.laneOpen";function w(t){try{window.localStorage.setItem(Fx,JSON.stringify(t))}catch{}}',
    ],
    ['sessionStorage', 'sessionStorage.getItem(Fx)'],
    ['indexedDB', 'indexedDB.open("x")'],
    ['openDatabase', 'window.openDatabase("x")'],
    ['a cookie', 'document.cookie="a=1"'],
    ['Cache Storage', 'await caches.open("x")'],
  ])('fires on %s', (_name, text) => {
    expect(storageUse(text).length).toBeGreaterThan(0);
  });

  // Must-not-fire: code that only looks similar is not a storage use.
  it.each([
    ['a plain component', 'function Zx(){const[e,t]=React.useState(!1);return e}'],
    ['a cache-like name', 'const lruCache=new Map;const cached=1'],
    ['a design token', 'tokens.colorNeutralBackground1'],
  ])('does not fire on %s', (_name, text) => {
    expect(storageUse(text)).toEqual([]);
  });
});

describe('guard controls (each pattern fires on what it is meant to catch)', () => {
  it.each([
    ['fetch call', 'await fetch(url)'],
    ['window.fetch', 'window.fetch'],
    ['XHR', 'new XMLHttpRequest()'],
    ['socket', 'new WebSocket(u)'],
    ['beacon', 'navigator.sendBeacon(u)'],
  ])('NETWORK matches a %s', (_n, text) => expect(NETWORK.test(text)).toBe(true));

  it.each([['createMcpFetch(callTool, routes)'], ['const fetchTypes = 1'], ['app.callServerTool({})']])(
    'NETWORK does not match %s',
    text => expect(NETWORK.test(text)).toBe(false)
  );

  it.each([['headers.Authorization'], ['Bearer abc'], ['access_token'], ['acquireToken()'], ['document.cookie']])(
    'TOKEN matches %s',
    text => expect(TOKEN.test(text)).toBe(true)
  );

  it('TOKEN does not match Fluent design tokens', () => {
    expect(TOKEN.test('tokens.colorNeutralBackground1')).toBe(false);
  });

  it.each([['localStorage.setItem'], ['sessionStorage'], ['indexedDB.open']])('STORAGE matches %s', text =>
    expect(STORAGE.test(text)).toBe(true)
  );

  it.each([['#fff'], ['#1a2b3c'], ['rgb(0,0,0)'], ['rgba(0,0,0,.5)'], ['hsl(1,2%,3%)']])(
    'RAW_COLOUR matches %s',
    text => expect(RAW_COLOUR.test(text)).toBe(true)
  );

  it('RAW_COLOUR does not match token references', () => {
    expect(RAW_COLOUR.test('tokens.colorNeutralBackground1')).toBe(false);
  });

  it('code() drops comments so documentation can name a forbidden API', () => {
    const stripped = 'a /* fetch( */ b // XMLHttpRequest\nc'
      .replace(/\/\*[\s\S]*?\*\//g, '')
      .replace(/(^|[^:])\/\/.*$/gm, '$1');
    expect(NETWORK.test(stripped)).toBe(false);
  });
});
