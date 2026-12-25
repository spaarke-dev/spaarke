/**
 * Rules browser API client (spaarke-rules-engine-r1 task 606, FR-39): the three BFF reads the page makes, through `authenticatedFetch`
 * (ADR-028). Reads only: this module has no write method, and every request is a GET.
 *
 *   - GET /api/rules/releases/current/rules?jurisdiction=&ipType=&ruleType=&trigger=&stage=&q=&skip=&top=   -> RulesPage   (task 606a)
 *   - GET /api/rules/releases/{releaseId}/rules/{ruleKey}?version=                                          -> RuleDetail  (task 606a)
 *   - GET /api/rules/reports/by-version?ruleKey=                                                            -> RuleVersionCount[]  (task 419)
 *
 * All three are administrator routes (SystemAdmin plus the docketing administrator marker): a caller without it gets 403, which the page
 * shows as "you need docketing administrator access", not as an error. Contract: notes/task-606a-rules-browser-reads.md.
 *
 * `stage` (task 606b, in parallel): an optional filter, a facet and an item field. The page sends `stage` only when the person picked one,
 * which is only possible when the response carried a stage facet, so the client works against a server that has none.
 *
 * `authenticatedFetch` THROWS on any non-2xx (`ApiError` carrying the parsed ProblemDetails) and on an exhausted 401 (`AuthError`); every
 * outcome is decided in the `catch` through `toFailure`, so a call here never throws.
 */

import type { AuthenticatedFetchFn } from '@spaarke/auth';
import { toFailure, type ApiResult } from '../../../_ebilling-shared/apiFailure';

// -------------------------------------------------------------------------------------------------------------------------------
// Wire types (camelCase)
// -------------------------------------------------------------------------------------------------------------------------------

export interface Facet {
  value: string;
  count: number;
}

/** Facets cover the whole release; filters never change them. `stages` is absent when the server does not send it (task 606b). */
export interface RuleFacets {
  jurisdictions: Facet[];
  ipTypes: Facet[];
  ruleTypes: Facet[];
  triggers: Facet[];
  stages?: Facet[];
}

/** One rule version in the list. `triggers` (every Action type code the rule triggers on, in its order) is the rule family. */
export interface RuleSummary {
  ruleKey: string;
  version: number;
  title: string;
  ruleType: string;
  jurisdictions: string[];
  ipTypes: string[];
  triggers: string[];
  /** Task 606b; absent or null before it. */
  stage?: string | null;
  assurance: string;
  /** Always starts "draft - not counsel-verified" in R1. */
  assuranceLabel: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  sourceCount: number;
}

export interface RulesPage {
  releaseId: string;
  versionLabel: string | null;
  contentHash: string;
  /** Every match across all pages. */
  total: number;
  skip: number;
  top: number;
  items: RuleSummary[];
  facets: RuleFacets;
}

export interface RuleSource {
  authorityCode: string;
  edition: string | null;
  locator: string;
  quote: string | null;
  url: string | null;
}

export interface RuleDetail {
  releaseId: string;
  versionLabel: string | null;
  ruleKey: string;
  version: number;
  title: string;
  ruleType: string;
  jurisdictions: string[];
  ipTypes: string[];
  triggers: string[];
  stage?: string | null;
  assurance: string;
  assuranceLabel: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  contentHash: string;
  /** Controlled English from the server's renderer; plain text with line breaks. */
  explanation: string;
  sources: RuleSource[];
}

/** One row of the by-version report: a rule version, how many Tasks it created (that the caller may read) and how many are still open. */
export interface RuleVersionCount {
  ruleKey: string;
  ruleVersion: number;
  releaseId: string;
  created: number;
  open: number;
}

/** What the person picked. An empty or absent member is "all". */
export interface RuleFilters {
  jurisdiction?: string;
  ipType?: string;
  ruleType?: string;
  trigger?: string;
  stage?: string;
  q?: string;
}

/** Page size of the list (ADR-051: pages of about 25-50, loaded as the person scrolls). */
export const PAGE_SIZE = 50;

export interface RulesBrowserApi {
  listRules(filters: RuleFilters, skip: number, top: number, signal?: AbortSignal): Promise<ApiResult<RulesPage>>;
  getRule(releaseId: string, ruleKey: string, version: number, signal?: AbortSignal): Promise<ApiResult<RuleDetail>>;
  /** The by-version report narrowed to one rule key. */
  getVersionCounts(ruleKey: string, signal?: AbortSignal): Promise<ApiResult<RuleVersionCount[]>>;
}

// -------------------------------------------------------------------------------------------------------------------------------
// URLs
// -------------------------------------------------------------------------------------------------------------------------------

const trimBase = (bffBaseUrl: string): string => bffBaseUrl.replace(/\/+$/, '');

/** The list URL. Empty filters are left out; `stage` is sent only when picked. */
export function listUrl(bffBaseUrl: string, filters: RuleFilters, skip: number, top: number): string {
  const q = new URLSearchParams();
  const add = (name: string, value: string | undefined): void => {
    const v = value?.trim();
    if (v) q.set(name, v);
  };
  add('jurisdiction', filters.jurisdiction);
  add('ipType', filters.ipType);
  add('ruleType', filters.ruleType);
  add('trigger', filters.trigger);
  add('stage', filters.stage);
  add('q', filters.q);
  q.set('skip', String(skip));
  q.set('top', String(top));
  return `${trimBase(bffBaseUrl)}/api/rules/releases/current/rules?${q.toString()}`;
}

/** The detail URL. Release ids contain `/`, so the id is encoded as one path segment. */
export function detailUrl(bffBaseUrl: string, releaseId: string, ruleKey: string, version: number): string {
  return `${trimBase(bffBaseUrl)}/api/rules/releases/${encodeURIComponent(releaseId)}/rules/${encodeURIComponent(ruleKey)}?version=${encodeURIComponent(String(version))}`;
}

export function countsUrl(bffBaseUrl: string, ruleKey: string): string {
  return `${trimBase(bffBaseUrl)}/api/rules/reports/by-version?ruleKey=${encodeURIComponent(ruleKey)}`;
}

// -------------------------------------------------------------------------------------------------------------------------------
// Reading a body (tolerant: a member this page does not know is ignored, a missing list is empty)
// -------------------------------------------------------------------------------------------------------------------------------

type Json = Record<string, unknown>;

const isObject = (v: unknown): v is Json => typeof v === 'object' && v !== null && !Array.isArray(v);
const text = (v: unknown, fallback = ''): string => (typeof v === 'string' ? v : fallback);
const textOrNull = (v: unknown): string | null => (typeof v === 'string' && v.length > 0 ? v : null);
const num = (v: unknown, fallback = 0): number => (typeof v === 'number' && Number.isFinite(v) ? v : fallback);
const texts = (v: unknown): string[] => (Array.isArray(v) ? v.filter((x): x is string => typeof x === 'string') : []);

/** Every trigger of a rule. An answer without `triggers` has one trigger at most, in `trigger`. */
const triggersOf = (raw: Json): string[] => (Array.isArray(raw.triggers) ? texts(raw.triggers) : texts([textOrNull(raw.trigger)]));

function facets(v: unknown): Facet[] {
  if (!Array.isArray(v)) return [];
  return v.filter(isObject).map(f => ({ value: text(f.value), count: num(f.count) }));
}

function summary(raw: Json): RuleSummary {
  return {
    ruleKey: text(raw.ruleKey),
    version: num(raw.version),
    title: text(raw.title),
    ruleType: text(raw.ruleType),
    jurisdictions: texts(raw.jurisdictions),
    ipTypes: texts(raw.ipTypes),
    triggers: triggersOf(raw),
    stage: textOrNull(raw.stage),
    assurance: text(raw.assurance),
    assuranceLabel: text(raw.assuranceLabel),
    effectiveFrom: text(raw.effectiveFrom),
    effectiveTo: textOrNull(raw.effectiveTo),
    sourceCount: num(raw.sourceCount),
  };
}

export function readPage(body: unknown): RulesPage {
  const raw: Json = isObject(body) ? body : {};
  const f: Json = isObject(raw.facets) ? raw.facets : {};
  const items = Array.isArray(raw.items) ? raw.items.filter(isObject).map(summary) : [];
  return {
    releaseId: text(raw.releaseId),
    versionLabel: textOrNull(raw.versionLabel),
    contentHash: text(raw.contentHash),
    total: num(raw.total, items.length),
    skip: num(raw.skip),
    top: num(raw.top, PAGE_SIZE),
    items,
    facets: {
      jurisdictions: facets(f.jurisdictions),
      ipTypes: facets(f.ipTypes),
      ruleTypes: facets(f.ruleTypes),
      triggers: facets(f.triggers),
      // Present only when the server sends it (task 606b): the page shows the stage filter only then.
      ...(Array.isArray(f.stages) ? { stages: facets(f.stages) } : {}),
    },
  };
}

export function readDetail(body: unknown): RuleDetail {
  const raw: Json = isObject(body) ? body : {};
  return {
    releaseId: text(raw.releaseId),
    versionLabel: textOrNull(raw.versionLabel),
    ruleKey: text(raw.ruleKey),
    version: num(raw.version),
    title: text(raw.title),
    ruleType: text(raw.ruleType),
    jurisdictions: texts(raw.jurisdictions),
    ipTypes: texts(raw.ipTypes),
    triggers: triggersOf(raw),
    stage: textOrNull(raw.stage),
    assurance: text(raw.assurance),
    assuranceLabel: text(raw.assuranceLabel),
    effectiveFrom: text(raw.effectiveFrom),
    effectiveTo: textOrNull(raw.effectiveTo),
    contentHash: text(raw.contentHash),
    explanation: text(raw.explanation),
    sources: Array.isArray(raw.sources)
      ? raw.sources.filter(isObject).map(s => ({
          authorityCode: text(s.authorityCode),
          edition: textOrNull(s.edition),
          locator: text(s.locator),
          quote: textOrNull(s.quote),
          url: textOrNull(s.url),
        }))
      : [],
  };
}

export function readCounts(body: unknown): RuleVersionCount[] {
  const raw: Json = isObject(body) ? body : {};
  if (!Array.isArray(raw.versions)) return [];
  return raw.versions.filter(isObject).map(v => ({
    ruleKey: text(v.ruleKey),
    ruleVersion: num(v.ruleVersion),
    releaseId: text(v.releaseId),
    created: num(v.created),
    open: num(v.open),
  }));
}

// -------------------------------------------------------------------------------------------------------------------------------
// The client
// -------------------------------------------------------------------------------------------------------------------------------

/** An abort the page asked for (the person moved on) is not a failure to show. */
export const ABORTED_STATUS = -1;

function isAbort(err: unknown): boolean {
  return typeof err === 'object' && err !== null && (err as { name?: unknown }).name === 'AbortError';
}

export function createRulesBrowserApi(fetchFn: AuthenticatedFetchFn, bffBaseUrl: string): RulesBrowserApi {
  async function get<T>(url: string, read: (body: unknown) => T, signal?: AbortSignal): Promise<ApiResult<T>> {
    try {
      const res = await fetchFn(url, { method: 'GET', signal });
      return { ok: true, value: read((await res.json()) as unknown) };
    } catch (err) {
      if (isAbort(err)) {
        return { ok: false, failure: { status: ABORTED_STATUS, errorCode: null, detail: null, signInFailed: false } };
      }
      return { ok: false, failure: toFailure(err) };
    }
  }

  return {
    listRules: (filters, skip, top, signal) => get(listUrl(bffBaseUrl, filters, skip, top), readPage, signal),
    getRule: (releaseId, ruleKey, version, signal) => get(detailUrl(bffBaseUrl, releaseId, ruleKey, version), readDetail, signal),
    getVersionCounts: (ruleKey, signal) => get(countsUrl(bffBaseUrl, ruleKey), readCounts, signal),
  };
}
