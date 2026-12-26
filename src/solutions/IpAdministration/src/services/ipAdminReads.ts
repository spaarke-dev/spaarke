/**
 * The two lists the IP Administration page fills its screens from (spaarke-ip-module-r1 task 044), read through `Xrm.WebApi` AS THE SIGNED-IN
 * ADMINISTRATOR: the filing types (every active row, hidden ones included, which the wizard lookups leave out) and a search of families or
 * rights by reference number or alias, for the renumber screen.
 *
 * Why not the BFF: task 027's admin routes change one row and have no list (the wizards' `/api/ip/lookups/filing-types` needs an IP type and an
 * office and drops hidden rows, so it cannot show what an administrator is hiding). These are simple read-only lists scoped to the caller
 * (docs/standards/DATA-ACCESS-DECISION-CRITERIA.md: a single-table read, host context), so Dataverse applies the caller's table and row
 * access: a record the administrator cannot read is not found, exactly as the renumber route's own read would answer 404.
 *
 * READ ONLY by construction (ADR-002, FR-07): the adapter has no write method; every change goes through `ipAdminApi.ts`.
 * Search terms are not logged (NFR-04): nothing in this module logs.
 */

import type { RenumberKind } from './ipAdminApi';

/** The minimal `Xrm.WebApi` read surface (injected; the tests pass a fake). */
export interface WebApiLike {
  retrieveMultipleRecords(entity: string, options: string): Promise<{ entities: Array<Record<string, unknown>>; nextLink?: string }>;
}

export interface FilingTypeRow {
  /** Lower case, bare. */
  id: string;
  code: string;
  /** Spaarke's name; never changed by a firm. */
  name: string;
  firmName: string | null;
  hidden: boolean;
  /** Spaarke's number suffix. */
  suffix: string | null;
  firmSuffix: string | null;
  ipType: string;
  offices: string;
  parentRule: string;
}

export interface RecordHit {
  id: string;
  kind: RenumberKind;
  referenceNumber: string;
  alias: string | null;
  /** The family's or right's title; shown to the administrator, never logged. */
  title: string | null;
}

export type ReadResult<T> = { ok: true; value: T; complete: boolean } | { ok: false };

export interface IpAdminReads {
  filingTypes(): Promise<ReadResult<FilingTypeRow[]>>;
  findRecords(kind: RenumberKind, term: string): Promise<ReadResult<RecordHit[]>>;
}

/** The OData options of the filing-type read, exported for the tests. */
export const FILING_TYPE_QUERY =
  '?$select=sprk_ipfilingtype_refid,sprk_code,sprk_name,sprk_iptype,sprk_officecodes,sprk_treatygroup,sprk_parentrule,sprk_numbersuffix,' +
  'sprk_firmnameoverride,sprk_ishidden,sprk_firmsuffixoverride&$filter=statecode eq 0&$orderby=sprk_code asc';

const FORMATTED = '@OData.Community.Display.V1.FormattedValue';
export const MIN_TERM = 2;
export const MAX_HITS = 25;
const MAX_TERM = 100;

const TABLES: Record<RenumberKind, { entity: string; idColumn: string }> = {
  family: { entity: 'sprk_ipfamily', idColumn: 'sprk_ipfamilyid' },
  right: { entity: 'sprk_ipright', idColumn: 'sprk_iprightid' },
};

/** The OData options of the record search, exported for the tests. The term is quote-doubled, then URL-encoded. */
export function recordSearchQuery(kind: RenumberKind, term: string): string {
  const t = encodeURIComponent(term.trim().slice(0, MAX_TERM).replace(/'/g, "''"));
  const { idColumn } = TABLES[kind];
  return (
    `?$select=${idColumn},sprk_name,sprk_referencenumber,sprk_referencenumberalias` +
    `&$filter=contains(sprk_referencenumber,'${t}') or contains(sprk_referencenumberalias,'${t}')` +
    `&$orderby=sprk_referencenumber asc&$top=${MAX_HITS}`
  );
}

function str(value: unknown): string | null {
  return typeof value === 'string' && value.length > 0 ? value : null;
}

/** A choice's label (formatted value), else its number as text, else empty. */
function choice(row: Record<string, unknown>, column: string): string {
  return str(row[column + FORMATTED]) ?? (typeof row[column] === 'number' ? String(row[column]) : '');
}

function filingTypeOf(row: Record<string, unknown>): FilingTypeRow | null {
  const id = str(row.sprk_ipfilingtype_refid);
  const code = str(row.sprk_code);
  if (!id || !code) return null;
  const offices = str(row.sprk_officecodes) ?? choice(row, 'sprk_treatygroup');
  return {
    id: id.replace(/[{}]/g, '').toLowerCase(),
    code,
    name: str(row.sprk_name) ?? code,
    firmName: str(row.sprk_firmnameoverride),
    hidden: row.sprk_ishidden === true,
    suffix: str(row.sprk_numbersuffix),
    firmSuffix: str(row.sprk_firmsuffixoverride),
    ipType: choice(row, 'sprk_iptype'),
    offices,
    parentRule: choice(row, 'sprk_parentrule'),
  };
}

export function createIpAdminReads(webApi: () => WebApiLike | undefined): IpAdminReads {
  return {
    async filingTypes() {
      const api = webApi();
      if (!api) return { ok: false };
      try {
        const result = await api.retrieveMultipleRecords('sprk_ipfilingtype_ref', FILING_TYPE_QUERY);
        const rows: FilingTypeRow[] = [];
        for (const raw of result.entities) {
          const row = filingTypeOf(raw);
          // A row with no id or code cannot be edited safely: the list is not complete.
          if (!row) return { ok: false };
          rows.push(row);
        }
        return { ok: true, value: rows, complete: !result.nextLink };
      } catch {
        return { ok: false };
      }
    },

    async findRecords(kind, term) {
      const api = webApi();
      if (!api || term.trim().length < MIN_TERM) return { ok: false };
      const { entity, idColumn } = TABLES[kind];
      try {
        const result = await api.retrieveMultipleRecords(entity, recordSearchQuery(kind, term));
        const hits: RecordHit[] = [];
        for (const raw of result.entities) {
          const id = str(raw[idColumn]);
          const referenceNumber = str(raw.sprk_referencenumber);
          if (!id || !referenceNumber) continue;
          hits.push({ id: id.replace(/[{}]/g, '').toLowerCase(), kind, referenceNumber, alias: str(raw.sprk_referencenumberalias), title: str(raw.sprk_name) });
        }
        return { ok: true, value: hits, complete: !result.nextLink && result.entities.length < MAX_HITS };
      } catch {
        return { ok: false };
      }
    },
  };
}
