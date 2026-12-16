/**
 * The Procedure list (ebilling-r1 task 196, owner choice A1): ONE `Xrm.WebApi` read of `sprk_procedure` with its versions expanded, run as
 * the signed-in user, so Dataverse applies the caller's own Read (task 121: Billing Administrator holds Global Read on Procedures and
 * versions). `ProcedureEndpoints` has no list route; the read is the only Dataverse access to these tables, and it is read only.
 *
 * uac-r2 condition 1: the list shows only what this read returns (nothing from the BFF is merged in), and a listed row never enables a
 * write button: opening a row loads the Procedure through `GET /procedures/{id}`, which decides. Exported pieces are pure for the tests.
 */

import type { IDataService } from '@spaarke/ui-components';
import { isGuid, cleanId } from './launch';
import type { LatestGuard } from './latestGuard';

export const PROCEDURE_TABLE = 'sprk_procedure';
/** `sprk_procedureversion.sprk_procedure` as the collection on `sprk_procedure` (SpaarkeMaster Other/Relationships/sprk_procedure.xml). */
export const VERSIONS_NAV = 'sprk_procedureversion_procedure_procedure';

/** Option values (`ProcedureEntity` / `ProcedureType` / `ProcedureAppliesTo` in ProcedureService.cs). */
export const STATUS_VALUE = { Active: 100000000, Retired: 100000001 } as const;
export const TYPE_VALUE: Record<string, number> = {
  Guideline: 100000000,
  RateCard: 100000001,
  BillingInstructions: 100000002,
  InternalStandard: 100000003,
  Other: 100000004,
};
const TYPE_BY_VALUE: Record<number, string> = Object.fromEntries(Object.entries(TYPE_VALUE).map(([k, v]) => [v, k]));
const APPLIES_BY_VALUE: Record<number, string> = { 100000000: 'AllRecords', 100000001: 'Firm', 100000002: 'AssignedRecordsOnly' };
const VERSION_STATUS_BY_VALUE: Record<number, string> = { 100000000: 'Draft', 100000001: 'Active', 100000002: 'Superseded', 100000003: 'Retired' };

/** The most rows the list reads; more means the filters should be narrowed (the page says so). */
export const LIST_LIMIT = 500;

export interface ProcedureListFilters {
  status: 'Active' | 'Retired';
  /** A `ProcedureType` name, or null for any. */
  type: string | null;
  /** A firm id, or null for any. */
  firmId: string | null;
}

export const DEFAULT_FILTERS: ProcedureListFilters = { status: 'Active', type: null, firmId: null };

export interface ProcedureListVersion {
  versionNumber: number;
  status: string;
  effectiveFrom: string | null;
  effectiveTo: string | null;
}

export interface ProcedureListRow {
  id: string;
  name: string;
  /** The `ProcedureType` name, or the formatted value for an unknown option. */
  type: string;
  appliesTo: string;
  firmId: string | null;
  firmName: string | null;
  status: string;
  /** The highest-numbered version the read returned, or null. */
  latestVersion: ProcedureListVersion | null;
}

export interface ProcedureList {
  rows: ProcedureListRow[];
  /** True when the read hit {@link LIST_LIMIT}. */
  truncated: boolean;
}

const FORMATTED = '@OData.Community.Display.V1.FormattedValue';

/** The OData options for the read. A firm id that is not a GUID is never put in the filter. */
export function buildListQuery(filters: ProcedureListFilters): string {
  const where = [`sprk_status eq ${STATUS_VALUE[filters.status]}`];
  if (filters.type && filters.type in TYPE_VALUE) where.push(`sprk_proceduretype eq ${TYPE_VALUE[filters.type]}`);
  if (filters.firmId && isGuid(filters.firmId)) where.push(`_sprk_firm_value eq ${cleanId(filters.firmId)}`);
  return (
    '?$select=sprk_procedureid,sprk_name,sprk_proceduretype,sprk_appliesto,_sprk_firm_value,sprk_status' +
    `&$filter=${where.join(' and ')}` +
    `&$expand=${VERSIONS_NAV}($select=sprk_versionnumber,sprk_status,sprk_effectivefrom,sprk_effectiveto)` +
    '&$orderby=sprk_name asc' +
    `&$top=${LIST_LIMIT}`
  );
}

const num = (v: unknown): number | null => (typeof v === 'number' ? v : null);
const text = (v: unknown): string | null => (typeof v === 'string' && v.length > 0 ? v : null);
const day = (v: unknown): string | null => (typeof v === 'string' && v.length >= 10 ? v.slice(0, 10) : null);

function option(row: Record<string, unknown>, column: string, names: Record<number, string>): string {
  const value = num(row[column]);
  return (value !== null ? names[value] : undefined) ?? text(row[`${column}${FORMATTED}`]) ?? 'Unknown';
}

/** One row of the read, as the list shows it: only the columns the read returned. */
export function toListRow(row: Record<string, unknown>): ProcedureListRow | null {
  const id = text(row.sprk_procedureid);
  if (!id) return null;
  const versions = Array.isArray(row[VERSIONS_NAV]) ? (row[VERSIONS_NAV] as Record<string, unknown>[]) : [];
  const latest = versions
    .map(v => ({
      versionNumber: num(v.sprk_versionnumber) ?? 0,
      status: option(v, 'sprk_status', VERSION_STATUS_BY_VALUE),
      effectiveFrom: day(v.sprk_effectivefrom),
      effectiveTo: day(v.sprk_effectiveto),
    }))
    .sort((a, b) => b.versionNumber - a.versionNumber)[0] ?? null;
  const statusValue = num(row.sprk_status);
  return {
    id: id.toLowerCase(),
    name: text(row.sprk_name) ?? '(no name)',
    type: option(row, 'sprk_proceduretype', TYPE_BY_VALUE),
    appliesTo: option(row, 'sprk_appliesto', APPLIES_BY_VALUE),
    firmId: text(row._sprk_firm_value),
    firmName: text(row[`_sprk_firm_value${FORMATTED}`]),
    status: statusValue === STATUS_VALUE.Retired ? 'Retired' : statusValue === STATUS_VALUE.Active ? 'Active' : (text(row[`sprk_status${FORMATTED}`]) ?? 'Unknown'),
    latestVersion: latest,
  };
}

export type ListResult = { ok: true; value: ProcedureList } | { ok: false; message: string };

/** Read the list. A read that fails is a failure with its message, never an empty list. */
export async function readProcedureList(data: Pick<IDataService, 'retrieveMultipleRecords'>, filters: ProcedureListFilters): Promise<ListResult> {
  try {
    const result = await data.retrieveMultipleRecords(PROCEDURE_TABLE, buildListQuery(filters));
    const rows = result.entities.map(toListRow).filter((r): r is ProcedureListRow => r !== null);
    return { ok: true, value: { rows, truncated: result.entities.length >= LIST_LIMIT } };
  } catch (err) {
    return { ok: false, message: err instanceof Error && err.message ? err.message : 'The Procedures could not be read.' };
  }
}

/** What a list load does to the page: the three states, applied only for the latest load. */
export interface ListLoadSink {
  /** A load started (the list shows loading). */
  begin: () => void;
  loaded: (list: ProcedureList) => void;
  failed: (message: string) => void;
}

/**
 * Read the list and apply the answer only when no later load has started since (a filter changed while this read was out): an older
 * response that arrives last must not overwrite the rows of the newer filters. Resolves true when its answer was applied.
 */
export async function loadLatestList(
  guard: LatestGuard,
  data: Pick<IDataService, 'retrieveMultipleRecords'>,
  filters: ProcedureListFilters,
  sink: ListLoadSink
): Promise<boolean> {
  const ticket = guard.next();
  sink.begin();
  const result = await readProcedureList(data, filters);
  if (!guard.isLatest(ticket)) return false;
  if (result.ok) sink.loaded(result.value);
  else sink.failed(result.message);
  return true;
}
