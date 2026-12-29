/**
 * The Create wizards' `IDataService` in the record-create widget (spaarkeai-mcp-bff-api-r3 task 029, FR-04, FR-05, FR-04g).
 *
 * The wizards read Dataverse only to fill their lookup fields: `retrieveMultipleRecords(table, "?$select=<id>,<name>&$filter=
 * contains(<name>,'text')...")` on `sprk_mattertype_ref`, `sprk_projecttype_ref` and `sprk_practicearea_ref` (`matterService.ts`
 * `searchMatterTypes` / `searchPracticeAreas`, `projectService.ts` `searchProjectTypes` / `searchPracticeAreas`), from the user's typing
 * and from the AI pre-fill's resolvers. Each such read becomes ONE call of the app-only `spaarke_search_record_lookup`
 * `{ recordType, field, query }` (task 025), read as the caller; its candidates `{ id, name }` come back as rows keyed by the columns
 * the wizard selected, so the wizard's own mapping reads them unchanged.
 *
 * Declined on purpose (task 025 review): `contact` (the wizards search it for attorney and paralegal, which Copilot may not set, FR-10)
 * and `sprk_organization` (outside counsel; the lookup tool has no organization target). Every other table, every single-row read and
 * every write (`createRecord`, `updateRecord`, `deleteRecord`) is refused: the widget writes only through `spaarke_commit_record_create`
 * when the user presses Finish. A refusal is a rejected promise with a plain message and makes no tool call.
 */
import type { IDataService } from '@spaarke/ui-components/types/serviceInterfaces';
import { cleanGuid } from '@spaarke/ui-components/utils/guid';
import type { WidgetMcpTransport } from '../../../shared/mcp/widgetMcpTransport';
import type { RecordType } from '../draft/draft';

export const LOOKUP_TOOL = 'spaarke_search_record_lookup';

/** The field label `spaarke_search_record_lookup` takes for each lookup table, per record type (RecordFieldSets labels). */
const LOOKUP_FIELDS: Readonly<Record<RecordType, Readonly<Record<string, string>>>> = {
  matter: { sprk_mattertype_ref: 'Matter Type', sprk_practicearea_ref: 'Practice Area' },
  project: { sprk_projecttype_ref: 'Project Type', sprk_practicearea_ref: 'Practice Area' },
};

/** Tables the wizards search that the widget declines (see the file header). */
const DECLINED: ReadonlySet<string> = new Set(['contact', 'sprk_organization']);

export const DECLINED_MESSAGE =
  'This field cannot be searched from Copilot. Set it in Spaarke after the record is created.';
export const NOT_SUPPORTED_MESSAGE = 'The Copilot create window does not read or change this data.';

/** A lookup search the widget runs (also used to resolve the draft's type and practice area hints). */
export interface LookupCandidate {
  id: string;
  name: string;
}

export class LookupSearchError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'LookupSearchError';
  }
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/**
 * The `$select` columns and the `contains(col,'text')` text of the wizard's OData query (quotes un-doubled).
 *
 * The wizards build the string UNENCODED (`matterService.ts` `searchMatterTypes`: only `'` is doubled), so the text may hold `&`, `%`
 * and `=` ("M&A", "Banking & Finance", "50%41"). It is therefore read from the RAW string: no split on `&`, no URL decoding (a decode
 * would turn `%41` into `A`).
 */
export function readLookupQuery(options: string | undefined): { idColumn?: string; nameColumn?: string; text: string } {
  const raw = options ?? '';
  const select = /\$select=([\w.,\s]*)/.exec(raw);
  const [idColumn, nameColumn] = (select?.[1] ?? '').split(',').map(s => s.trim());
  const match = /\$filter=contains\(\s*[\w.]+\s*,\s*'((?:[^']|'')*)'\s*\)/.exec(raw);
  return {
    idColumn: idColumn || undefined,
    nameColumn: nameColumn || undefined,
    text: match ? match[1].replace(/''/g, "'") : '',
  };
}

/** Searches one lookup field of the record type through the tool. Rejects with the tool's message when it refuses. */
export async function searchLookup(
  transport: WidgetMcpTransport,
  recordType: RecordType,
  field: string,
  query: string
): Promise<{ candidates: LookupCandidate[]; idColumn: string; nameColumn: string }> {
  const result = await transport.callTool(LOOKUP_TOOL, { recordType, field, query });
  const body = result.structuredContent;
  if (result.isError || !isRecord(body)) {
    const message =
      (isRecord(body) && typeof body.message === 'string' && body.message) ||
      result.content?.find(c => c.type === 'text' && c.text)?.text ||
      'The choices could not be read right now.';
    throw new LookupSearchError(message);
  }
  const candidates: LookupCandidate[] = [];
  if (Array.isArray(body.candidates)) {
    for (const c of body.candidates) {
      if (isRecord(c) && typeof c.id === 'string' && typeof c.name === 'string') {
        candidates.push({ id: cleanGuid(c.id), name: c.name });
      }
    }
  }
  return {
    candidates,
    idColumn: typeof body.idColumn === 'string' ? body.idColumn : '',
    nameColumn: typeof body.nameColumn === 'string' ? body.nameColumn : '',
  };
}

/** The field label the lookup tool takes for a wizard table, or undefined when the widget does not search that table. */
export function lookupFieldOf(recordType: RecordType, table: string): string | undefined {
  return LOOKUP_FIELDS[recordType][table.toLowerCase()];
}

/** The wizards' `IDataService` over the lookup tool (lookups only; see the file header). */
export function createMcpDataService(transport: WidgetMcpTransport, recordType: RecordType): IDataService {
  const refuse = (): Promise<never> => Promise.reject(new Error(NOT_SUPPORTED_MESSAGE));
  return {
    createRecord: refuse,
    retrieveRecord: refuse,
    updateRecord: refuse,
    deleteRecord: refuse,
    async retrieveMultipleRecords(entityName, options) {
      const table = (entityName ?? '').toLowerCase();
      if (DECLINED.has(table)) throw new Error(DECLINED_MESSAGE);
      const field = lookupFieldOf(recordType, table);
      if (!field) throw new Error(NOT_SUPPORTED_MESSAGE);
      const query = readLookupQuery(options);
      const found = await searchLookup(transport, recordType, field, query.text);
      // Rows keyed by the columns the wizard selected (it reads exactly those), falling back to the tool's own column names.
      const idColumn = query.idColumn ?? found.idColumn;
      const nameColumn = query.nameColumn ?? found.nameColumn;
      return { entities: found.candidates.map(c => ({ [idColumn]: c.id, [nameColumn]: c.name })) };
    },
  };
}
