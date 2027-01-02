/**
 * IP Administration API client (spaarke-ip-module-r1 task 044, FR-27): the five calls this page makes to the BFF, all under `/api/ip/admin`
 * (task 027), through `authenticatedFetch` (ADR-028). Every WRITE the page makes is one of these calls and nothing else (ADR-002): the page
 * has no `Xrm.WebApi` write, and `ipAdminReads.ts` has no write method (a test scans the source for both).
 *
 *   - GET   /api/ip/admin/numbering                         -> NumberingSetting   (also the page's gate: 403 = not an IP administrator)
 *   - PUT   /api/ip/admin/numbering                         -> NumberingSetting   (pattern, scope; an invalid pattern is 400 with the reason)
 *   - PATCH /api/ip/admin/filing-types/{id}                 -> 204               (only the three firm columns; the BFF refuses the rest)
 *   - POST  /api/ip/admin/{families|rights}/{id}/renumber   -> RenumberResult    (the old number is kept in the alias)
 *   - GET   /api/ip/admin/unfinished                        -> UnfinishedList     (what stays unfinished on IP rights; nothing is changed)
 *
 * The wire shapes are task 027's (`IpAdminService.NumberingSetting`, `RenumberResult`), camelCase. `authenticatedFetch` THROWS on a non-2xx
 * (`ApiError` with the parsed ProblemDetails) and on an exhausted 401; each method catches that and returns `{ ok: false, failure }`.
 * The failure's `detail` is the BFF's own sentence ("Nothing was changed: ..."), shown to the administrator as it is.
 */

import type { AuthenticatedFetchFn } from '@spaarke/auth';
import { toFailure, type ApiResult } from '../../../_ebilling-shared/apiFailure';

export type NumberScope = 'firm' | 'client' | 'type';
export const NUMBER_SCOPES: readonly NumberScope[] = ['firm', 'client', 'type'];

/** The firm's pattern and scope; `problem` is set (and the others null) when the stored value does not parse. */
export interface NumberingSetting {
  pattern: string | null;
  scope: NumberScope | null;
  problem: string | null;
}

/** The new number, and the earlier numbers kept for search and intake matching (a `, `-separated list; null when there are none). */
export interface RenumberResult {
  referenceNumber: string;
  alias: string | null;
}

/** The records a renumber applies to; the table decides the route. */
export type RenumberKind = 'family' | 'right';

/** What a firm may change on a filing type. A key left out is not sent; `null` clears the override (the BFF also clears on a blank). */
export interface FilingTypeChange {
  firmName?: string | null;
  hidden?: boolean;
  firmSuffix?: string | null;
}

/** The three firm columns, which are the only keys this client ever sends for a filing type. */
export const FIRM_COLUMNS = { firmName: 'sprk_firmnameoverride', hidden: 'sprk_ishidden', firmSuffix: 'sprk_firmsuffixoverride' } as const;

/** The kinds of the unfinished follow-ups (`IpUnfinishedList.Kinds`), in the order the server gives them. */
export const UNFINISHED_KINDS = [
  'CHANGE_OPEN',
  'CHANGE_NOT_USABLE',
  'OTHER_FILING_DATE',
  'ENGINE_REFUSED',
  'MISTAKE_NOT_TRUSTED',
  'SETTLEMENT_NOT_TRUSTED',
  'ANSWERS_DIFFER',
  'FILING_TYPE_ACTION',
  'PRIORITY_STATEMENT',
  'NOT_PAID_NOT_CLOSED',
] as const;

/** One entry; `kind` and `code` are the server's own, so a newer server's are kept as they are. */
export interface UnfinishedEntry {
  kind: string;
  /** Null when the entry is not about one right. */
  right: { id: string; name: string | null } | null;
  code: string | null;
  /** ISO time; null when it is not known. */
  since: string | null;
}

export interface UnfinishedList {
  entries: UnfinishedEntry[];
  /** There are also entries for rights the administrator can't open; statements about priority are not part of it. */
  othersExist: boolean;
  /** The kinds whose source could not be read, or not all of it. */
  notRead: string[];
  /** There are more entries than the list goes through. */
  notComplete: boolean;
}

export interface IpAdminApi {
  getNumbering(): Promise<ApiResult<NumberingSetting>>;
  setNumbering(pattern: string, scope: NumberScope): Promise<ApiResult<NumberingSetting>>;
  changeFilingType(id: string, change: FilingTypeChange): Promise<ApiResult<null>>;
  renumber(kind: RenumberKind, id: string, number: string): Promise<ApiResult<RenumberResult>>;
  getUnfinished(): Promise<ApiResult<UnfinishedList>>;
}

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

const bare = (id: string): string => id.replace(/[{}]/g, '').toLowerCase();

const malformed = (what: string): ApiResult<never> => ({
  ok: false,
  failure: { status: 0, errorCode: null, detail: `The server's answer to ${what} was not understood, so nothing is shown as saved.`, signInFailed: false },
});

function text(value: unknown): string | null {
  return typeof value === 'string' && value.length > 0 ? value : null;
}

/** The numbering setting of a body, or null when the body is not one. Exported for the tests. */
export function readNumbering(body: unknown): NumberingSetting | null {
  if (typeof body !== 'object' || body === null || Array.isArray(body)) return null;
  const o = body as Record<string, unknown>;
  const pattern = text(o.pattern);
  const scope = NUMBER_SCOPES.find(s => s === o.scope) ?? null;
  const problem = text(o.problem);
  if (!pattern && !problem) return null;
  return { pattern, scope, problem };
}

/** The renumber result of a body, or null when it is not one. Exported for the tests. */
export function readRenumber(body: unknown): RenumberResult | null {
  if (typeof body !== 'object' || body === null || Array.isArray(body)) return null;
  const o = body as Record<string, unknown>;
  const referenceNumber = text(o.referenceNumber);
  return referenceNumber ? { referenceNumber, alias: text(o.alias) } : null;
}

/**
 * The unfinished follow-ups of a body, or null when it is not one. An entry that can't be understood makes the whole body unreadable:
 * leaving it out would show less than the server said. Exported for the tests.
 */
export function readUnfinished(body: unknown): UnfinishedList | null {
  if (typeof body !== 'object' || body === null || Array.isArray(body)) return null;
  const o = body as Record<string, unknown>;
  if (!Array.isArray(o.entries) || !Array.isArray(o.notRead) || typeof o.othersExist !== 'boolean' || typeof o.notComplete !== 'boolean') return null;
  if (!o.notRead.every(kind => text(kind) !== null)) return null;
  const entries: UnfinishedEntry[] = [];
  for (const raw of o.entries as unknown[]) {
    const e = (raw ?? {}) as Record<string, unknown>;
    const kind = text(e.kind);
    const right = e.right as Record<string, unknown> | null | undefined;
    const id = bare(text(right?.id) ?? '');
    if (!kind || (right && !GUID.test(id))) return null;
    entries.push({ kind, right: right ? { id, name: text(right.name) } : null, code: text(e.code), since: text(e.since) });
  }
  return { entries, othersExist: o.othersExist, notRead: o.notRead as string[], notComplete: o.notComplete };
}

/** The alias text as a list of earlier numbers. The BFF joins them with a comma (`IpReferenceNumberAllocator.AppendAlias`). */
export function aliasList(alias: string | null | undefined): string[] {
  return (alias ?? '')
    .split(',')
    .map(a => a.trim())
    .filter(a => a.length > 0);
}

export function createIpAdminApi(authenticatedFetch: AuthenticatedFetchFn, baseUrl: string): IpAdminApi {
  const root = `${baseUrl.replace(/\/+$/, '')}/api/ip/admin`;
  const jsonInit = (method: string, body: unknown): RequestInit => ({
    method,
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  });

  return {
    async getNumbering() {
      try {
        const res = await authenticatedFetch(`${root}/numbering`, { method: 'GET' });
        const setting = readNumbering((await res.json()) as unknown);
        return setting ? { ok: true, value: setting } : malformed('the numbering setting');
      } catch (err) {
        return { ok: false, failure: toFailure(err) };
      }
    },

    async setNumbering(pattern, scope) {
      try {
        const res = await authenticatedFetch(`${root}/numbering`, jsonInit('PUT', { pattern, scope }));
        const setting = readNumbering((await res.json()) as unknown);
        return setting ? { ok: true, value: setting } : malformed('the numbering change');
      } catch (err) {
        return { ok: false, failure: toFailure(err) };
      }
    },

    async changeFilingType(id, change) {
      if (!GUID.test(bare(id))) return malformed('a filing type that has no valid id');
      const body: Record<string, unknown> = {};
      if (change.firmName !== undefined) body[FIRM_COLUMNS.firmName] = change.firmName;
      if (change.hidden !== undefined) body[FIRM_COLUMNS.hidden] = change.hidden;
      if (change.firmSuffix !== undefined) body[FIRM_COLUMNS.firmSuffix] = change.firmSuffix;
      try {
        await authenticatedFetch(`${root}/filing-types/${bare(id)}`, jsonInit('PATCH', body));
        return { ok: true, value: null };
      } catch (err) {
        return { ok: false, failure: toFailure(err) };
      }
    },

    async renumber(kind, id, number) {
      if (!GUID.test(bare(id))) return malformed('a record that has no valid id');
      const segment = kind === 'family' ? 'families' : 'rights';
      try {
        const res = await authenticatedFetch(`${root}/${segment}/${bare(id)}/renumber`, jsonInit('POST', { number }));
        const result = readRenumber((await res.json()) as unknown);
        return result ? { ok: true, value: result } : malformed('the renumber');
      } catch (err) {
        return { ok: false, failure: toFailure(err) };
      }
    },

    async getUnfinished() {
      try {
        const res = await authenticatedFetch(`${root}/unfinished`, { method: 'GET' });
        const list = readUnfinished((await res.json()) as unknown);
        return list ? { ok: true, value: list } : { ok: false, failure: { status: 0, errorCode: null, detail: null, signInFailed: false } };
      } catch (err) {
        return { ok: false, failure: toFailure(err) };
      }
    },
  };
}
