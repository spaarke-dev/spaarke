/**
 * @jest-environment node
 *
 * Source guard for the record-create widget's isolation rules (spaarkeai-mcp-bff-api-r3 task 029; spec FR-04g, NFR-06, ADR-021,
 * ADR-028 A10). Copied from the email compose widget's guard (r2 task 040) with two differences:
 *  - this widget calls tools by name itself (the draft read, the lookup search, the commit/discard), so the guard pins WHICH tools
 *    (exactly those three) instead of "none";
 *  - the built page holds the Console Create wizards from `@spaarke/ui-components`, whose shared code contains two paths this widget
 *    never reaches: `useSseStream`'s own-token `fetch` (taken only when no `authenticatedFetch` is injected; the widget always injects
 *    one) and `xrmContext`'s `Xrm` probe (Dataverse hosts only). They are a BASELINE: the built page must hold exactly these and no
 *    more, so a new request, token or Xrm path in the bundle fails here. That they are never run is proven at runtime by
 *    `App.test.tsx` (a throwing `fetch`, an `XMLHttpRequest.open` spy and a counting `window.Xrm` getter in every test).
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
const XRM = /\bXrm\b|getXrm|window\.parent|window\.top/;
const HTML_OR_NAVIGATION =
  /dangerouslySetInnerHTML|\binnerHTML\b|\bouterHTML\b|insertAdjacentHTML|window\.open\s*\(|\blocation\.(?:href|assign|replace)\b/;
/** A tool named in a string literal: `spaarke_...`. */
const TOOL_NAME = /['"`](spaarke_[a-z_]+)['"`]/g;

const BUILT_FORBIDDEN =
  /(?<![\w.])fetch\s*\(|\.fetch\s*\(|XMLHttpRequest|sendBeacon|localStorage|sessionStorage|indexedDB|document\.cookie|acquireToken|\bBearer\b|\bmsal\b|\bXrm\b/g;
/** The known, unreached matches in the shared wizard code (see the file header). A new one fails; a removed one asks for an update. */
const BUILT_BASELINE: Readonly<Record<string, number>> = { 'fetch(': 1, Bearer: 1, Xrm: 1 };
const BUILT = resolve(__dirname, '../../dist/index.html');

const files = sourceFiles(SRC);
const label = (f: string) => relative(SRC, f).replace(/\\/g, '/');

describe('widget source surface', () => {
  it('scans the real source files (not an empty set)', () => {
    expect(files.map(label)).toEqual(
      expect.arrayContaining([
        'main.tsx',
        'App.tsx',
        'draft/draft.ts',
        'adapters/mcpDataService.ts',
        'adapters/mcpUploadService.ts',
        'adapters/recordCreateFetch.ts',
        'progress/usePrefillProgress.ts',
        'progress/PrefillProgress.tsx',
      ])
    );
  });

  it('calls fetch, XMLHttpRequest, sockets or beacons nowhere in this widget src/', () => {
    expect(files.filter(f => NETWORK.test(code(f))).map(label)).toEqual([]);
  });

  it('reads or stores no token or credential', () => {
    expect(files.filter(f => TOKEN.test(code(f))).map(label)).toEqual([]);
  });

  it('uses no browser storage', () => {
    expect(files.filter(f => STORAGE.test(code(f))).map(label)).toEqual([]);
  });

  it('touches no Xrm and no parent frame', () => {
    expect(files.filter(f => XRM.test(code(f))).map(label)).toEqual([]);
  });

  it('renders no HTML from text and never navigates or opens a window itself', () => {
    expect(files.filter(f => HTML_OR_NAVIGATION.test(code(f))).map(label)).toEqual([]);
  });

  it('takes the theme from the host context only (ADR-021)', () => {
    expect(files.filter(f => PAGE_THEME.test(code(f))).map(label)).toEqual([]);
  });

  it('writes no hex, rgb or hsl colour (Fluent v9 semantic tokens only, ADR-021)', () => {
    expect(files.filter(f => RAW_COLOUR.test(code(f))).map(label)).toEqual([]);
  });

  it('names exactly the three record-create tools: the draft read, the lookup search and the commit', () => {
    const named = new Set(files.flatMap(f => [...code(f).matchAll(TOOL_NAME)].map(m => m[1])));
    expect([...named].sort()).toEqual(['spaarke_commit_record_create', 'spaarke_get_record_draft', 'spaarke_search_record_lookup']);
  });

  // dist/ exists after `npm run build`. The build script runs this file as its last step (npm_lifecycle_event=build), and there a missing dist/
  // fails instead of skipping, so the scan cannot pass vacuously in CI's build-only jobs.
  const built = existsSync(BUILT) || process.env.npm_lifecycle_event === 'build' ? it : it.skip;
  built('the built page holds the three tools and no request, storage, token or Xrm path beyond the known baseline', () => {
    const html = readFileSync(BUILT, 'utf8');
    expect(html).toContain('spaarke_get_record_draft'); // the guard is looking at the right file
    expect(html).toContain('spaarke_search_record_lookup');
    expect(html).toContain('spaarke_commit_record_create');
    const counts: Record<string, number> = {};
    for (const m of html.matchAll(BUILT_FORBIDDEN)) counts[m[0]] = (counts[m[0]] ?? 0) + 1;
    expect(counts).toEqual(BUILT_BASELINE);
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

  it.each([['createMcpFetch(callTool, routes)'], ['authenticatedFetch(url)'], ['app.callServerTool({})'], ['typeof fetch']])(
    'NETWORK does not match %s',
    text => expect(NETWORK.test(text)).toBe(false)
  );

  it.each([['headers.Authorization'], ['Bearer abc'], ['access_token'], ['acquireToken()']])('TOKEN matches %s', text =>
    expect(TOKEN.test(text)).toBe(true)
  );

  it.each([['#fff'], ['rgb(0,0,0)'], ['hsl(1,2%,3%)']])('RAW_COLOUR matches %s', text =>
    expect(RAW_COLOUR.test(text)).toBe(true)
  );

  it.each([['window.Xrm.Utility'], ['getXrm()'], ['window.parent.postMessage(m)']])('XRM matches %s', text =>
    expect(XRM.test(text)).toBe(true)
  );

  it.each([
    ['dangerouslySetInnerHTML', '<div dangerouslySetInnerHTML={{__html: x}} />'],
    ['innerHTML', 'el.innerHTML = x'],
    ['window.open', 'window.open(url)'],
    ['location.href', 'window.location.href = url'],
  ])('HTML_OR_NAVIGATION matches %s', (_n, text) => expect(HTML_OR_NAVIGATION.test(text)).toBe(true));

  it('TOOL_NAME finds a tool named in a call', () => {
    expect([..."callTool('spaarke_send_email', {})".matchAll(TOOL_NAME)].map(m => m[1])).toEqual(['spaarke_send_email']);
  });

  it.each([
    ['a fetch call', 'a=await fetch(u)'],
    ['a fetch method call', 'await window.fetch(u)'],
    ['XHR', 'new XMLHttpRequest'],
    ['a beacon', 'navigator.sendBeacon(u)'],
    ['localStorage', 'localStorage.getItem(k)'],
    ['sessionStorage', 'sessionStorage.setItem(k,v)'],
    ['indexedDB', 'window.indexedDB.open("db")'],
    ['a cookie', 'document.cookie="a=1"'],
    ['a bearer token', '"Bearer "+t'],
    ['MSAL', 'new msal.PublicClientApplication(c)'],
    ['a token request', 'await app.acquireToken({scopes})'],
    ['Xrm', 'window.Xrm.WebApi'],
  ])('BUILT_FORBIDDEN matches %s', (_n, text) => expect(new RegExp(BUILT_FORBIDDEN.source).test(text)).toBe(true));

  it.each([['new WebSocket'], ['matchMedia("(prefers-reduced-motion)")'], ['authenticatedFetch(u)'], ['prefetch (x)']])(
    'BUILT_FORBIDDEN does not match framework text %s',
    text => expect(new RegExp(BUILT_FORBIDDEN.source).test(text)).toBe(false)
  );
});
