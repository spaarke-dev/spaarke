/**
 * The page's launch envelope: the matter whose layer to show, from the Xrm `data` envelope or the query string (`parseDataParams` in
 * `@spaarke/ui-components` decodes both). The same record-id convention as the other record pages: `matterId`, or `id` with
 * `typename=sprk_matter` (a form command / view row). A launch hint is never a gate: a missing, malformed or foreign id yields `undefined`
 * and the page opens on the caller's own profile, with no matter layer. Exported for the tests.
 */

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

/** A record id without braces, lower case (ADR-044: bare and lower case). */
export function cleanId(id: string): string {
  return id.replace(/[{}]/g, '').trim().toLowerCase();
}

/** The matter id to open at launch, or `undefined` for the caller's own profile. */
export function parseMatterLaunch(params: Record<string, string | undefined>): string | undefined {
  const typename = (params.typename ?? '').trim().toLowerCase();
  if (typename && typename !== 'sprk_matter') return undefined;
  const id = cleanId(params.matterId ?? params.matterid ?? params.id ?? '');
  return GUID.test(id) ? id : undefined;
}
