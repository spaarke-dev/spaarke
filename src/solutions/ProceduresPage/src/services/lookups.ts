/**
 * Read-only Dataverse access for the Procedures page (ebilling-r1 task 196; copied from RuleReview `services/firmLookup.ts`).
 *
 * Two reads go through `Xrm.WebApi` as the signed-in user, both read only (owner choice A1; DATA-ACCESS-DECISION-CRITERIA "simple lookup,
 * host-context" and "single-entity read"): the Procedure list (`procedureList.ts`) and the firm and contact pickers here. The data
 * service is deliberately READ-ONLY: every write method throws, so nothing on this page can write a Dataverse row directly (ADR-002). A
 * Procedure and its versions are changed only through the BFF (`procedureApi.ts`).
 *
 * The searches are the shared ones: `searchOrganizationsAsLookup` (the wizards' firm search) and `searchContactsAsLookup`.
 */

import {
  getXrm,
  searchContactsAsLookup,
  searchOrganizationsAsLookup,
  type IDataService,
  type ILookupItem,
  type INavigationService,
} from '@spaarke/ui-components';

const READ_ONLY = 'The Procedures page does not write Dataverse rows; Procedures are changed only through the BFF (ADR-002).';

/** The page's data service: reads through `Xrm.WebApi` (resolved at call time), writes throw. */
export function createReadOnlyDataService(): IDataService {
  const webApi = () => {
    const api = getXrm()?.WebApi;
    if (!api) throw new Error('Xrm.WebApi is not available. The Procedures page needs a Dataverse-hosted context for its list and lookups.');
    return api;
  };

  return {
    retrieveRecord: (entityName, id, options) => webApi().retrieveRecord(entityName, id, options),
    retrieveMultipleRecords: async (entityName, options) => {
      const result = await webApi().retrieveMultipleRecords(entityName, options);
      return { entities: result.entities as Record<string, unknown>[] };
    },
    createRecord: () => Promise.reject(new Error(READ_ONLY)),
    updateRecord: () => Promise.reject(new Error(READ_ONLY)),
    deleteRecord: () => Promise.reject(new Error(READ_ONLY)),
  };
}

export const FIRM_TABLE = 'sprk_organization';
export const CONTACT_TABLE = 'contact';

export interface Lookups {
  /** The host's navigation service: with it the pickers open the Dataverse side pane; without it they search inline. */
  readonly navigationService?: INavigationService;
  searchFirms(query: string): Promise<ILookupItem[]>;
  searchContacts(query: string): Promise<ILookupItem[]>;
  /** The names of the given records of `table`, by lower-case id; an id that cannot be resolved is left out. */
  names(table: typeof FIRM_TABLE | typeof CONTACT_TABLE, ids: readonly string[]): Promise<Record<string, string>>;
}

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const CHUNK = 20;
const NAME_COLUMN: Record<string, { id: string; name: string }> = {
  [FIRM_TABLE]: { id: 'sprk_organizationid', name: 'sprk_organizationname' },
  [CONTACT_TABLE]: { id: 'contactid', name: 'fullname' },
};

export function createLookups(data: IDataService = createReadOnlyDataService(), navigationService?: INavigationService): Lookups {
  return {
    navigationService,
    searchFirms: query => searchOrganizationsAsLookup(data, query),
    searchContacts: query => searchContactsAsLookup(data, query),

    async names(table, ids) {
      const cols = NAME_COLUMN[table];
      const valid = Array.from(new Set(ids.filter(id => GUID.test(id)).map(id => id.toLowerCase())));
      const out: Record<string, string> = {};
      for (let i = 0; i < valid.length; i += CHUNK) {
        const chunk = valid.slice(i, i + CHUNK);
        const filter = chunk.map(id => `${cols.id} eq ${id}`).join(' or ');
        const result = await data.retrieveMultipleRecords(table, `?$select=${cols.id},${cols.name}&$filter=${filter}`);
        for (const row of result.entities) {
          const id = row[cols.id];
          const name = row[cols.name];
          if (typeof id === 'string' && typeof name === 'string') out[id.toLowerCase()] = name;
        }
      }
      return out;
    },
  };
}
