/**
 * The read-only Dataverse data service of the e-billing pages that read lookups through `Xrm.WebApi` as the signed-in user (#2866): Rule
 * Review's firm lookup (task 077) and the Procedures page's list and pickers (task 196), which had identical copies of it.
 *
 * Reads go through `Xrm.WebApi`, resolved at call time (DATA-ACCESS-DECISION-CRITERIA "simple lookup, host-context"). It is deliberately
 * READ-ONLY: every write member rejects, so nothing on these pages can write a Dataverse row directly (ADR-002). The page passes its own
 * wording for the two errors, so a user sees the same text as before.
 */

import { getXrm, type IDataService } from '@spaarke/ui-components';

export interface ReadOnlyDataServiceMessages {
  /** The error every write member rejects with. */
  readOnly: string;
  /** The error a read throws when this frame has no `Xrm.WebApi`. */
  unavailable: string;
}

/** A data service that reads through `Xrm.WebApi` (resolved at call time) and rejects every write. */
export function createReadOnlyDataService(messages: ReadOnlyDataServiceMessages): IDataService {
  const webApi = () => {
    const api = getXrm()?.WebApi;
    if (!api) throw new Error(messages.unavailable);
    return api;
  };

  return {
    retrieveRecord: (entityName, id, options) => webApi().retrieveRecord(entityName, id, options),
    retrieveMultipleRecords: async (entityName, options) => {
      const result = await webApi().retrieveMultipleRecords(entityName, options);
      return { entities: result.entities as Record<string, unknown>[] };
    },
    createRecord: () => Promise.reject(new Error(messages.readOnly)),
    updateRecord: () => Promise.reject(new Error(messages.readOnly)),
    deleteRecord: () => Promise.reject(new Error(messages.readOnly)),
  };
}
