/**
 * The Rules Browser API client (task 606): the URLs it builds, what it makes of a failure, and that it only ever reads.
 */

import * as fs from 'fs';
import * as path from 'path';
import { ApiError, AuthError } from '@spaarke/auth';
import { PAGE_SIZE, countsUrl, createRulesBrowserApi, detailUrl, listUrl, readDetail, readPage } from '../services/rulesBrowserApi';
import { BASE, RELEASE_ID, makeServer, problem } from './testKit';

describe('listUrl', () => {
  it('sends only the filters that are set, with skip and top', () => {
    const url = new URL(listUrl(BASE, { jurisdiction: 'US', ipType: 'PATENT', q: ' non-final ' }, 50, PAGE_SIZE));
    expect(url.pathname).toBe('/api/rules/releases/current/rules');
    expect(Object.fromEntries(url.searchParams)).toEqual({ jurisdiction: 'US', ipType: 'PATENT', q: 'non-final', skip: '50', top: '50' });
  });

  it('leaves out an empty filter and never sends stage unless it is picked', () => {
    const none = new URL(listUrl(`${BASE}/`, { jurisdiction: '', trigger: undefined, q: '  ' }, 0, 50));
    expect([...none.searchParams.keys()].sort()).toEqual(['skip', 'top']);
    expect(none.searchParams.has('stage')).toBe(false);
    expect(new URL(listUrl(BASE, { stage: 'PROSECUTION' }, 0, 50)).searchParams.get('stage')).toBe('PROSECUTION');
  });

  it('asks for a page size within the server limit (default 50, at most 500)', () => {
    expect(PAGE_SIZE).toBeLessThanOrEqual(50);
  });
});

describe('detailUrl and countsUrl', () => {
  it('encodes the release id as one path segment (it contains a slash)', () => {
    const url = detailUrl(BASE, RELEASE_ID, 'US-R001', 2);
    expect(url).toBe(`${BASE}/api/rules/releases/docketing%2F2026.12.1/rules/US-R001?version=2`);
    expect(new URL(url).pathname.split('/')).toHaveLength(7);
  });

  it('narrows the report to one rule key', () => {
    expect(countsUrl(BASE, 'US-R001')).toBe(`${BASE}/api/rules/reports/by-version?ruleKey=US-R001`);
  });
});

describe('readPage', () => {
  it('has no stage facet against a server that does not send one, and has it when the server does', () => {
    expect(readPage({ items: [], facets: { jurisdictions: [], ipTypes: [], ruleTypes: [], triggers: [] } }).facets.stages).toBeUndefined();
    const page = readPage({ items: [], facets: { stages: [{ value: 'PROSECUTION', count: 3 }] } });
    expect(page.facets.stages).toEqual([{ value: 'PROSECUTION', count: 3 }]);
  });

  it('reads every facet by the name the server gives it', () => {
    // The names of ReleaseRuleFacets, which ReleaseRulesAuthTests.List_Contract holds on the server's side.
    const answer = {
      jurisdictions: [{ value: 'US', count: 5 }],
      ipTypes: [{ value: 'PATENT', count: 4 }],
      ruleTypes: [{ value: 'Watch', count: 3 }],
      triggers: [{ value: 'US.PAT.GRANTED', count: 2 }],
      stages: [{ value: 'unset', count: 1 }],
    };
    expect(readPage({ items: [], facets: answer }).facets).toEqual(answer);
  });

  it('reads an empty or malformed body as an empty page', () => {
    const page = readPage('nonsense');
    expect(page.items).toEqual([]);
    expect(page.total).toBe(0);
    expect(page.facets.jurisdictions).toEqual([]);
  });
});

describe('the triggers of a rule', () => {
  const both = (raw: Record<string, unknown>) => [readPage({ items: [raw] }).items[0].triggers, readDetail(raw).triggers];

  it('reads the whole list', () => {
    expect(both({ triggers: ['A.PAID', 'A.LAPSED'] })).toEqual([['A.PAID', 'A.LAPSED'], ['A.PAID', 'A.LAPSED']]);
    expect(both({ trigger: 'A.PAID', triggers: ['A.PAID'] })).toEqual([['A.PAID'], ['A.PAID']]);
  });

  it('reads an answer that has only trigger', () => {
    expect(both({ trigger: 'A.PAID' })).toEqual([['A.PAID'], ['A.PAID']]);
  });

  it('is empty when the answer has neither', () => {
    expect(both({ trigger: null })).toEqual([[], []]);
  });
});

describe('createRulesBrowserApi failures', () => {
  const api = (err: unknown) => createRulesBrowserApi((async () => { throw err; }) as never, BASE);

  it('turns a 403 into a failure with status 403 (the page shows the access state, not an error)', async () => {
    const result = await api(problem(403, null)).listRules({}, 0, 50);
    expect(result.ok).toBe(false);
    if (!result.ok) expect(result.failure.status).toBe(403);
  });

  it('carries the stable errorCode of a ProblemDetails', async () => {
    const result = await api(problem(404, 'rules.release.none_applied')).listRules({}, 0, 50);
    expect(!result.ok && result.failure.errorCode).toBe('rules.release.none_applied');
  });

  it('marks an exhausted sign-in', async () => {
    const result = await api(new AuthError('token', 'x' as never)).listRules({}, 0, 50);
    expect(!result.ok && result.failure.signInFailed).toBe(true);
  });

  it('never throws on a network failure', async () => {
    const result = await api(new TypeError('Failed to fetch')).getVersionCounts('US-R001');
    expect(!result.ok && result.failure.status).toBe(0);
  });

  it('is an ApiError the client understands', () => {
    expect(problem(500, 'x')).toBeInstanceOf(ApiError);
  });
});

describe('the page makes no write call (task 606 negative criterion)', () => {
  it('every request the client makes is a GET', async () => {
    const server = makeServer();
    const client = createRulesBrowserApi(server.fetchFn, BASE);
    await client.listRules({ jurisdiction: 'US' }, 0, 50);
    await client.getRule(RELEASE_ID, 'US-R001', 1);
    await client.getVersionCounts('US-R001');
    expect(server.calls).toHaveLength(3);
    expect(server.calls.map(c => c.method)).toEqual(['GET', 'GET', 'GET']);
  });

  it('no source file of the page names a write verb, builds a request body or uses Xrm.WebApi', () => {
    const src = path.join(__dirname, '..');
    const files: string[] = [];
    const walk = (dir: string): void => {
      for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
        const full = path.join(dir, entry.name);
        if (entry.isDirectory()) {
          if (entry.name !== '__tests__') walk(full);
        } else if (/\.tsx?$/.test(entry.name)) files.push(full);
      }
    };
    walk(src);
    expect(files.length).toBeGreaterThan(8);
    for (const file of files) {
      const code = fs.readFileSync(file, 'utf8');
      // Strip comments so the docs that SAY "no write call" do not trip the scan.
      const live = code.replace(/\/\*[\s\S]*?\*\//g, '').replace(/^\s*\/\/.*$/gm, '');
      expect({ file: path.basename(file), write: /\b(POST|PUT|PATCH|DELETE)\b/.test(live) }).toEqual({ file: path.basename(file), write: false });
      expect({ file: path.basename(file), body: /FormData|\bbody\s*:\s*(JSON|String|new)|\bmethod\s*:\s*'(?!GET')/.test(live) }).toEqual({ file: path.basename(file), body: false });
      expect({ file: path.basename(file), xrm: /Xrm\.WebApi|getXrm\(/.test(live) }).toEqual({ file: path.basename(file), xrm: false });
    }
  });
});

describe('wording', () => {
  it('the retired outcome name appears nowhere in the page', () => {
    const src = path.join(__dirname, '..');
    const files: string[] = [];
    const walk = (dir: string): void => {
      for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
        const full = path.join(dir, entry.name);
        if (entry.isDirectory()) {
          if (entry.name !== '__tests__') walk(full);
        } else if (/\.tsx?$/.test(entry.name)) files.push(full);
      }
    };
    walk(src);
    for (const file of files) {
      expect({ file: path.basename(file), has: /missed/i.test(fs.readFileSync(file, 'utf8')) }).toEqual({ file: path.basename(file), has: false });
    }
  });
});
