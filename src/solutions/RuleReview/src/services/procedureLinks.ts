/**
 * The Procedure a rule set belongs to, read for display (ebilling-r1 #4531).
 *
 * Billing chooses a Procedure's rules by the Procedure's own "Applies to" (`ProcedureResolver`), not by the rule set's older scope, which the
 * rule set API still returns. So for such a set the page shows the Procedure's setting. It is a simple read as the signed-in user through
 * `Xrm.WebApi`, like the firm names (`firmLookup.ts`): Dataverse applies the caller's own Read, and nothing here writes.
 */

import type { IDataService } from '@spaarke/ui-components';

export interface ProcedureLink {
  /** Null when the caller cannot read the Procedure. */
  name: string | null;
  /** `sprk_procedure.sprk_appliesto` in words, or null when it is not readable or not known here. */
  appliesTo: string | null;
  firmId: string | null;
  /**
   * Whether the Procedure has a Draft version, the only one whose rules can be changed (`FindDraftProcedureVersionAsync` in RuleSetService.cs).
   * Read for one rule set only; absent when it is not known, and then the page offers what the server's flags allow.
   */
  hasDraftVersion?: boolean;
}

/** True only when it is known that the server would refuse every change to these rules (`ruleset.no_draft_version`). */
export const hasNoDraftVersion = (procedure: ProcedureOf): boolean =>
  procedure !== null && procedure !== 'unknown' && procedure.hasDraftVersion === false;

/** True when the rule set is known to belong to a Procedure: the server never publishes it here (`ruleset.procedure_publish`). */
export const isProcedureSet = (procedure: ProcedureOf): boolean => procedure !== null && procedure !== 'unknown';

/** The Procedure of one rule set: its link, null for a set with no Procedure, or `unknown` when the read failed. */
export type ProcedureOf = ProcedureLink | null | 'unknown';

/** Links by rule set id (lower case), or `unknown` when the read failed. */
export type ProcedureLinkMap = Readonly<Record<string, ProcedureLink | null>> | 'unknown';

export interface ProcedureLinks {
  /** The rule sets that belong to a Procedure; one that is not in the map has none. */
  all(): Promise<ProcedureLinkMap>;
  /** One rule set; `unknown` also when its row was not returned, so that is never taken for "no Procedure". */
  of(ruleSetId: string): Promise<ProcedureOf>;
}

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

/** `ProcedureAppliesTo` in ProcedureService.cs, in the Procedures page's words. */
const APPLIES_TO: Record<number, string> = { 100000000: 'All records', 100000001: 'Firm', 100000002: 'Assigned records only' };

/** `ProcedureEntity.VersionStatusDraft` in ProcedureService.cs. */
const VERSION_DRAFT = 100000000;

const QUERY =
  '?$select=sprk_rulesetid,_sprk_procedure_value&$expand=sprk_Procedure($select=sprk_name,sprk_appliesto,_sprk_firm_value)&$filter=';

const text = (value: unknown): string | null => (typeof value === 'string' && value ? value : null);

export function createProcedureLinks(data: Pick<IDataService, 'retrieveMultipleRecords'>): ProcedureLinks {
  /** Undefined when not known: the read failed, or returned no version (none yet, or none the caller may read). */
  async function readHasDraft(procedureId: string): Promise<boolean | undefined> {
    if (!GUID.test(procedureId)) return undefined;
    try {
      const { entities } = await data.retrieveMultipleRecords(
        'sprk_procedureversion',
        `?$select=sprk_status&$filter=_sprk_procedure_value eq ${procedureId}`
      );
      return entities.length === 0 ? undefined : entities.some(v => v['sprk_status'] === VERSION_DRAFT);
    } catch {
      return undefined;
    }
  }

  async function read(filter: string, withDraft = false): Promise<ProcedureLinkMap> {
    try {
      const result = await data.retrieveMultipleRecords('sprk_ruleset', `${QUERY}${filter}`);
      const out: Record<string, ProcedureLink | null> = {};
      for (const row of result.entities) {
        const id = text(row['sprk_rulesetid'])?.toLowerCase();
        if (!id) continue;
        if (!row['_sprk_procedure_value']) {
          out[id] = null;
          continue;
        }
        const procedure = (row['sprk_Procedure'] ?? {}) as Record<string, unknown>;
        out[id] = {
          name: text(procedure['sprk_name']),
          appliesTo: APPLIES_TO[procedure['sprk_appliesto'] as number] ?? null,
          firmId: text(procedure['_sprk_firm_value'])?.toLowerCase() ?? null,
        };
        const hasDraft = withDraft ? await readHasDraft(String(row['_sprk_procedure_value']).toLowerCase()) : undefined;
        if (hasDraft !== undefined) out[id] = { ...out[id]!, hasDraftVersion: hasDraft };
      }
      return out;
    } catch {
      return 'unknown';
    }
  }

  return {
    all: () => read('_sprk_procedure_value ne null'),
    async of(ruleSetId) {
      const id = ruleSetId.toLowerCase();
      if (!GUID.test(id)) return 'unknown';
      const links = await read(`sprk_rulesetid eq ${id}`, true);
      return links === 'unknown' || !(id in links) ? 'unknown' : links[id];
    },
  };
}

export const procedureOf = (links: ProcedureLinkMap, ruleSetId: string): ProcedureOf =>
  links === 'unknown' ? 'unknown' : (links[ruleSetId.toLowerCase()] ?? null);

/** Where a Procedure's rules apply, in words. A firm next to another setting narrows it, so it is named too. */
export function describeProcedureScope(link: ProcedureLink, firmNames: Record<string, string>): string {
  if (link.appliesTo === null) return 'Set on its Procedure';
  if (!link.firmId) return link.appliesTo === 'Firm' ? 'Firm (none chosen)' : link.appliesTo;
  const firm = firmNames[link.firmId] ?? link.firmId;
  return link.appliesTo === 'Firm' ? `Firm: ${firm}` : `${link.appliesTo} (firm: ${firm})`;
}
