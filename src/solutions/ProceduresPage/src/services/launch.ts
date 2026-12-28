/**
 * The page's launch envelope (ebilling-r1 task 196; copied from RuleReview `services/launch.ts`, DEF-069). The page can open straight on
 * one Procedure: from the Procedure form's "Manage in Procedures page" command (`Xrm.Navigation.navigateTo` with
 * `data=procedureId%3D{guid}`), from a URL (`?procedureId={guid}`), or as `id` + `typename=sprk_procedure`. `parseDataParams`
 * (`@spaarke/ui-components`) decodes both the Xrm data envelope and the raw query string; this module validates its result.
 *
 * A launch id is only a hint (uac-r2 condition 5): the page loads it through `GET /procedures/{id}`, which decides. A missing id, a
 * malformed id or a `typename` other than `sprk_procedure` yields `undefined`, and the page opens on the list. There is no error state.
 */

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

/** A record id without braces, lower case (ADR-044: bare and lower case). */
export function cleanId(id: string): string {
  return id.replace(/[{}]/g, '').trim().toLowerCase();
}

/** The Procedure id to open at launch, or `undefined` to open the list. */
export function parseProcedureLaunch(params: Record<string, string | undefined>): string | undefined {
  const typename = (params.typename ?? '').trim().toLowerCase();
  if (typename && typename !== 'sprk_procedure') return undefined;
  const id = cleanId(params.procedureId ?? params.procedureid ?? params.id ?? '');
  return GUID.test(id) ? id : undefined;
}

/** True when `id` is a bare GUID (used before an id from a list row or a lookup is put in a query). */
export const isGuid = (id: string): boolean => GUID.test(cleanId(id));
