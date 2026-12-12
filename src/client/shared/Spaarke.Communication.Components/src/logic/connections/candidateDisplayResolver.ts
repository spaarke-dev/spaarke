/**
 * candidateDisplayResolver — resolves association candidates' display values (primary name and, where the table has
 * one, the record number) through the READER'S OWN ACCESS.
 *
 * Candidate names are resolved through the reader's own access; provenance tokens are not a source of display values.
 * The read goes through the host's Xrm.WebApi-compatible bridge (`IPolymorphicWebApi` — the same `webApi` every host
 * already passes in `IResolverWriteContext`), so a record the reader cannot read comes back as `null` and is shown by
 * type only.
 *
 * Which columns to read comes from the `sprk_recordtype_ref` catalog, through the same cached helpers the regarding
 * write path uses (`resolveRecordDisplayNameFieldName` / `resolveRecordNumberFieldName`, SRFR-052 / FR-A4-01), with
 * {@link PRIMARY_NAME_FALLBACK} for a table the catalog does not map. One `retrieveMultipleRecords` per table (ids
 * chunked), so a panel of N candidates costs one read per table, not one per record.
 */
import {
  cleanGuid,
  normalizeRecordRef,
  resolveRecordDisplayNameFieldName,
  resolveRecordNumberFieldName,
  type IPolymorphicWebApi,
} from '@spaarke/ui-components';
import { candidateDisplayKey, type CandidateDisplayValue } from './provenance';

/**
 * Primary-name column per table, for a table whose `sprk_recordtype_ref` row has no `sprk_recorddisplaynamefield`.
 * The catalog is authoritative; this only keeps common targets from showing no name. (Moved from the
 * CommunicationConnections PCF so both surfaces share one copy.)
 */
export const PRIMARY_NAME_FALLBACK: Readonly<Partial<Record<string, string>>> = {
  contact: 'fullname',
  account: 'name',
  sprk_matter: 'sprk_mattername',
  sprk_organization: 'sprk_name',
  sprk_project: 'sprk_name',
  sprk_invoice: 'sprk_name',
  sprk_event: 'sprk_name',
  sprk_servicerequest: 'sprk_name',
  sprk_workassignment: 'sprk_name',
};

/** A candidate to resolve: table logical name + record id. */
export interface CandidateDisplayTarget {
  entity: string;
  id: string;
}

/** Ids per read — keeps the `$filter` well inside URL limits. */
const IDS_PER_READ = 25;

function text(value: unknown): string | undefined {
  if (typeof value === 'string') return value.trim() || undefined;
  if (typeof value === 'number') return String(value);
  return undefined;
}

async function readRows(
  webApi: IPolymorphicWebApi,
  entity: string,
  idAttr: string,
  fields: string[],
  ids: string[]
): Promise<Record<string, unknown>[]> {
  const select = [idAttr, ...fields].join(',');
  const filter = ids.map(id => `${idAttr} eq ${id}`).join(' or ');
  const result = await webApi.retrieveMultipleRecords(entity, `?$select=${select}&$filter=(${filter})`, ids.length);
  return result.entities;
}

async function resolveTable(
  webApi: IPolymorphicWebApi,
  entity: string,
  ids: string[],
  out: Map<string, CandidateDisplayValue | null>,
  failed: Set<string>
): Promise<void> {
  const catalogName = await resolveRecordDisplayNameFieldName(webApi, entity);
  const nameField = catalogName ?? PRIMARY_NAME_FALLBACK[entity] ?? null;
  const numberField = await resolveRecordNumberFieldName(webApi, entity);
  const idAttr = `${entity}id`;
  const allFields = [nameField, numberField].filter((f): f is string => !!f && f !== idAttr);

  // The column sets to try, in order. A failed read is retried once without the number column (the catalog may name a
  // number column this table does not have), then — for a guessed (fallback) name column only — without the name, so a
  // readable record still shows its number and link. When every attempt fails the chunk is unreadable (fails closed).
  const attempts: string[][] = [allFields];
  if (numberField && allFields.includes(numberField)) attempts.push(allFields.filter(f => f !== numberField));
  if (!catalogName && nameField && allFields.includes(nameField)) attempts.push(allFields.filter(f => f !== nameField));

  for (let i = 0; i < ids.length; i += IDS_PER_READ) {
    const chunk = ids.slice(i, i + IDS_PER_READ);
    let fields: string[] = allFields;
    let rows: Record<string, unknown>[] | null = null;
    let lastError: unknown;
    for (const attempt of attempts) {
      try {
        rows = await readRows(webApi, entity, idAttr, attempt, chunk);
        fields = attempt;
        break;
      } catch (err) {
        lastError = err;
      }
    }
    if (rows === null) console.warn(`[CandidateDisplay] could not read ${entity} candidates:`, lastError);
    const byId = new Map<string, Record<string, unknown>>();
    for (const row of rows ?? []) {
      const rowId = text(row[idAttr]);
      if (rowId) byId.set(cleanGuid(rowId), row);
    }
    for (const id of chunk) {
      const key = candidateDisplayKey(entity, id);
      const row = byId.get(id);
      if (rows === null) failed.add(key);
      out.set(
        key,
        row
          ? {
              name: nameField && fields.includes(nameField) ? text(row[nameField]) : undefined,
              recordNumber: numberField && fields.includes(numberField) ? text(row[numberField]) : undefined,
            }
          : null
      );
    }
  }
}

/** Display values plus the candidates whose read FAILED (an error, as opposed to a record the read did not return). */
export interface CandidateDisplayResolution {
  /** Every target: a value (readable) or `null` (not readable, or the read failed). */
  values: Map<string, CandidateDisplayValue | null>;
  /**
   * Keys ({@link candidateDisplayKey}) whose read failed (network, throttling, a column error every retry hit). They are
   * `null` in `values` too; a caller that keeps values (a panel's cache) should not keep these, so a later read can
   * try again.
   */
  failed: Set<string>;
}

/**
 * Resolve display values for candidates through the reader's own access. Every target gets an entry: a value when the
 * reader can read the record, `null` when it cannot (not returned, an error, an invalid table name or id). Never
 * throws. Failed reads are listed in `failed` as well.
 */
export async function resolveCandidateDisplayValuesDetailed(
  webApi: IPolymorphicWebApi,
  targets: readonly CandidateDisplayTarget[]
): Promise<CandidateDisplayResolution> {
  const out = new Map<string, CandidateDisplayValue | null>();
  const failed = new Set<string>();
  const idsByTable = new Map<string, string[]>();
  for (const t of targets) {
    const key = candidateDisplayKey(t.entity, t.id);
    if (out.has(key)) continue;
    // Only a valid table name and GUID reach the query; anything else is not readable.
    const ref = normalizeRecordRef(t.entity, t.id);
    if (!ref) {
      out.set(key, null);
      continue;
    }
    const { entityType: entity, id } = ref;
    const ids = idsByTable.get(entity) ?? [];
    if (!ids.includes(id)) ids.push(id);
    idsByTable.set(entity, ids);
  }
  await Promise.all(
    Array.from(idsByTable.entries()).map(async ([entity, ids]) => {
      try {
        await resolveTable(webApi, entity, ids, out, failed);
      } catch (err) {
        console.warn(`[CandidateDisplay] could not resolve ${entity} candidates:`, err);
        for (const id of ids) {
          const key = candidateDisplayKey(entity, id);
          out.set(key, null);
          failed.add(key);
        }
      }
    })
  );
  return { values: out, failed };
}

/**
 * Resolve display values for candidates through the reader's own access. Every target gets an entry: a value when the
 * reader can read the record, `null` when it cannot (not returned, an error, an invalid table name or id). Never
 * throws.
 */
export async function resolveCandidateDisplayValues(
  webApi: IPolymorphicWebApi,
  targets: readonly CandidateDisplayTarget[]
): Promise<Map<string, CandidateDisplayValue | null>> {
  return (await resolveCandidateDisplayValuesDetailed(webApi, targets)).values;
}
