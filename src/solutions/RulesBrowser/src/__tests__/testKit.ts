/**
 * Shared builders for the Rules Browser tests (spaarke-rules-engine-r1 task 606): a fixture release and a fake BFF behind the page's real
 * `authenticatedFetch` seam, so the page is tested through its real URLs and every call it makes is on record.
 *
 * The fake follows the contract in notes/task-606a-rules-browser-reads.md: filters ignore case, `jurisdiction` must equal one of the rule's
 * office codes, `q` is a substring of the key or the title, `total` counts every match, facets cover the whole release and never change with
 * the filters. With `withStage` it also behaves like task 606b (a `stage` filter, facet and item field).
 */

import { ApiError } from '@spaarke/auth';
import type { AuthenticatedFetchFn } from '@spaarke/auth';
import type { RuleDetail, RuleFacets, RuleSummary, RuleVersionCount, RulesPage } from '../services/rulesBrowserApi';

export const BASE = 'https://bff.example.com';
export const RELEASE_ID = 'docketing/2026.12.1';
export const RELEASE_LABEL = '2026.12.1';
export const CONTENT_HASH = 'sha256:aaaa';
export const DRAFT_LABEL = 'draft - not counsel-verified (migrated draft)';

const STAGES = ['FILING', 'PROSECUTION', 'GRANT', 'MAINTENANCE', 'APPEALS', 'FORMALITIES'];
const TRIGGERS = ['US.PAT.OA.NONFINAL.MAILED', 'US.PAT.OA.FINAL.MAILED', 'EP.PAT.GRANT.NOTICE'];

/** `n` rules: even ones US patents, odd ones EP, every third a trademark; stages cycle and every seventh rule has none. */
export function fixtureRules(n: number, withStage: boolean): RuleSummary[] {
  return Array.from({ length: n }, (_, i) => {
    const num = String(i + 1).padStart(3, '0');
    const office = i % 2 === 0 ? 'US' : 'EP';
    return {
      ruleKey: `${office}-R${num}`,
      version: 1,
      title: `${office} rule ${num}: ${i % 3 === 0 ? 'non-final rejection reply' : 'annual fee'}`,
      ruleType: i % 5 === 0 ? 'Watch' : 'DeadlineFamily',
      jurisdictions: [office],
      ipTypes: [i % 3 === 0 ? 'TRADEMARK' : 'PATENT'],
      triggers: [TRIGGERS[i % TRIGGERS.length]],
      ...(withStage ? { stage: i % 7 === 6 ? null : STAGES[i % STAGES.length] } : {}),
      assurance: 'migrated-draft',
      assuranceLabel: DRAFT_LABEL,
      effectiveFrom: '1900-01-01',
      effectiveTo: null,
      sourceCount: 1,
    };
  });
}

function facetOf(values: (string | null | undefined)[]): { value: string; count: number }[] {
  const counts = new Map<string, number>();
  for (const v of values) counts.set(v ?? 'unset', (counts.get(v ?? 'unset') ?? 0) + 1);
  return [...counts.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([value, count]) => ({ value, count }));
}

export function facetsOf(rules: RuleSummary[], withStage: boolean): RuleFacets {
  return {
    jurisdictions: facetOf(rules.flatMap(r => r.jurisdictions)),
    ipTypes: facetOf(rules.flatMap(r => r.ipTypes)),
    ruleTypes: facetOf(rules.map(r => r.ruleType)),
    triggers: facetOf(rules.flatMap(r => r.triggers)),
    ...(withStage ? { stages: facetOf(rules.map(r => r.stage)) } : {}),
  };
}

export const EXPLANATION = [
  'Rule US-R001 version 1, release docketing/2026.12.1.',
  'Assurance: draft - not counsel-verified.',
  'When a non-final rejection is mailed, create a Task to reply, due 3 months after the mailing date.',
].join('\n');

/** An `ApiError` as `authenticatedFetch` throws it, with a ProblemDetails body. */
export function problem(status: number, errorCode: string | null): ApiError {
  return new ApiError(`HTTP ${status}`, status, { status, title: 'x', errorCode } as never);
}

export interface Call {
  url: string;
  method: string | undefined;
  pathname: string;
  query: URLSearchParams;
}

export interface ServerOptions {
  /** How many rules the release holds (default 120). */
  rules?: number;
  /** The rule triggers of the first rule (task 405ad: a rule with a list). */
  firstTriggers?: string[];
  /** Behave like task 606b: stage filter, facet and item field. */
  withStage?: boolean;
  /** Every route answers 403. */
  forbidden?: boolean;
  /** The list answers this problem instead of a page. */
  listProblem?: ApiError;
  /** The detail route answers this problem. */
  detailProblem?: ApiError;
  /** The list request with this 0-based index answers this problem (a later page fails). */
  failRequest?: (requestIndex: number) => ApiError | undefined;
  /** The by-version report answers this problem. */
  countsProblem?: ApiError;
  /** The by-version rows (default: v1 of every rule created 7, 2 open). */
  counts?: RuleVersionCount[];
  /** The sources of every rule (default: one). */
  sources?: RuleDetail['sources'];
  /** The content hash for page `n` (0-based, from the second request on): the release changes under the scroll. */
  hashForRequest?: (requestIndex: number) => string;
}

export interface FakeServer {
  fetchFn: AuthenticatedFetchFn;
  calls: Call[];
  listCalls: () => Call[];
  rules: RuleSummary[];
}

const json = (body: unknown) => ({ json: async () => body }) as never;

export function makeServer(opts: ServerOptions = {}): FakeServer {
  const withStage = opts.withStage ?? false;
  const rules = fixtureRules(opts.rules ?? 120, withStage);
  if (opts.firstTriggers) rules[0].triggers = opts.firstTriggers;
  const calls: Call[] = [];
  let listRequests = 0;

  const fetchFn = (async (url: string, init?: RequestInit) => {
    const u = new URL(url);
    const call: Call = { url, method: init?.method, pathname: u.pathname, query: u.searchParams };
    calls.push(call);
    if (opts.forbidden) throw problem(403, null);

    if (u.pathname === '/api/rules/releases/current/rules') {
      if (opts.listProblem) throw opts.listProblem;
      const index = listRequests++;
      const failure = opts.failRequest?.(index);
      if (failure) throw failure;
      const q = u.searchParams;
      const has = (name: string): string | null => (q.get(name) ? q.get(name) : null);
      const lc = (s: string): string => s.toLowerCase();
      const matches = rules.filter(
        r =>
          (!has('jurisdiction') || r.jurisdictions.some(j => lc(j) === lc(has('jurisdiction') ?? ''))) &&
          (!has('ipType') || r.ipTypes.some(t => lc(t) === lc(has('ipType') ?? ''))) &&
          (!has('ruleType') || lc(r.ruleType) === lc(has('ruleType') ?? '')) &&
          (!has('trigger') || r.triggers.some(t => lc(t) === lc(has('trigger') ?? ''))) &&
          (!withStage || !has('stage') || lc(r.stage ?? 'unset') === lc(has('stage') ?? '')) &&
          (!has('q') || lc(r.ruleKey).includes(lc(has('q') ?? '')) || lc(r.title).includes(lc(has('q') ?? '')))
      );
      const skip = Number(q.get('skip') ?? 0);
      const top = Number(q.get('top') ?? 50);
      const page: RulesPage = {
        releaseId: RELEASE_ID,
        versionLabel: RELEASE_LABEL,
        contentHash: index > 0 && opts.hashForRequest ? opts.hashForRequest(index) : CONTENT_HASH,
        total: matches.length,
        skip,
        top,
        items: matches.slice(skip, skip + top),
        facets: facetsOf(rules, withStage),
      };
      return json(page);
    }

    // The release id contains `/`, so a client that does not encode it as one segment does not match this route (and gets the 404 below).
    const detail = /^\/api\/rules\/releases\/([^/]+)\/rules\/([^/]+)$/.exec(u.pathname);
    if (detail) {
      if (opts.detailProblem) throw opts.detailProblem;
      const releaseId = decodeURIComponent(detail[1]);
      const ruleKey = decodeURIComponent(detail[2]);
      const version = Number(u.searchParams.get('version') ?? 1);
      const rule = rules.find(r => r.ruleKey === ruleKey && r.version === version);
      if (!rule || releaseId !== RELEASE_ID) throw problem(404, 'rules.rule.not_found');
      const body: RuleDetail = {
        releaseId: RELEASE_ID,
        versionLabel: RELEASE_LABEL,
        ruleKey: rule.ruleKey,
        version: rule.version,
        title: rule.title,
        ruleType: rule.ruleType,
        jurisdictions: rule.jurisdictions,
        ipTypes: rule.ipTypes,
        triggers: rule.triggers,
        ...(withStage ? { stage: rule.stage } : {}),
        assurance: rule.assurance,
        assuranceLabel: rule.assuranceLabel,
        effectiveFrom: rule.effectiveFrom,
        effectiveTo: rule.effectiveTo,
        contentHash: CONTENT_HASH,
        explanation: EXPLANATION,
        sources: opts.sources ?? [{ authorityCode: 'USC-35', edition: '2024', locator: '133', quote: 'abandoned if the applicant fails to reply', url: 'https://example.gov/35usc133' }],
      };
      return json(body);
    }

    if (u.pathname === '/api/rules/reports/by-version') {
      if (opts.countsProblem) throw opts.countsProblem;
      const key = u.searchParams.get('ruleKey');
      const versions = (opts.counts ?? [{ ruleKey: key ?? '', ruleVersion: 1, releaseId: RELEASE_ID, created: 7, open: 2 }]).filter(v => !key || v.ruleKey === key);
      return json({ versions });
    }

    throw problem(404, 'test.unrouted');
  }) as AuthenticatedFetchFn;

  return { fetchFn, calls, listCalls: () => calls.filter(c => c.pathname === '/api/rules/releases/current/rules'), rules };
}
