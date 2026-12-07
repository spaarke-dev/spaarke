/**
 * Current-form identity for the RecordSection control: the entity logical name
 * and record id, read off the PCF context.
 *
 * Its own module because `pcf-scripts` allows exactly one export in
 * `index.ts` (`[pcf-1023]`).
 *
 * Neither surface is in `@types/powerapps-component-framework`, so both reads
 * go through a cast: `context.mode.contextInfo` first, `context.page` second.
 * No entity name is compiled into this control: it works on any form.
 */

interface IEntityContextSurfaces {
  mode?: { contextInfo?: { entityTypeName?: string; entityId?: string } };
  page?: { entityTypeName?: string; entityId?: string };
}

/** Resolved current-form identity. Empty strings mean "not determinable". */
export interface ISectionEntityContext {
  entityName: string;
  /** Record GUID without braces, or `''` on a create form. */
  recordId: string;
}

/** Never throws: a host with neither surface yields empty strings. */
export function resolveSectionEntityContext(context: unknown): ISectionEntityContext {
  const surfaces = context as IEntityContextSurfaces | null | undefined;
  const contextInfo = surfaces?.mode?.contextInfo;
  const page = surfaces?.page;
  const rawId = contextInfo?.entityId || page?.entityId || '';
  return {
    entityName: contextInfo?.entityTypeName || page?.entityTypeName || '',
    recordId: rawId.replace(/[{}]/g, ''),
  };
}
