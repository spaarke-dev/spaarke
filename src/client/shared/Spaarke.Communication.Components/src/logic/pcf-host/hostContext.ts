/**
 * Host-form context helpers shared by the Communication* PCFs (#2967; copied between ConversationPanel and
 * MessageActions; #2866 added the form-column reader and the page shape). `cleanGuid` comes from `@spaarke/ui-components` (ADR-044: one GUID normaliser) and is passed in, so
 * this module stays free of that package's barrel. The readers are the PCF's own one-liners over the host form
 * (`getXrm('page')` ...): `getXrm` itself is never passed around, because the Xrm capability guard follows every
 * `getXrm` value to its uses.
 */
/**
 * The members of the host form's `Xrm.Page` the readers call. The typed `XrmContext` declares no `data.entity` or
 * `getAttribute`, so each PCF's reader casts `getXrm('page')?.Page` to this shape (#2866: one declaration, not one
 * per PCF).
 */
export interface IHostFormPage {
  data?: { entity?: { getId?: () => unknown; getEntityName?: () => unknown } };
  getAttribute?: (name: string) => { getValue?: () => unknown } | null | undefined;
}

export interface IHostContextDeps {
  /** The host form's record id (raw, e.g. `{ABC-...}`), or undefined. */
  readEntityId: () => unknown;
  /** The host form's entity logical name, or undefined. */
  readEntityName: () => unknown;
  cleanGuid: (id: string | null | undefined) => string;
  /**
   * The host form's value for a column, or undefined. Optional: only PCFs that read a form column pass it. The
   * value comes from the form that is already loaded, never from Dataverse.
   */
  readAttributeValue?: (name: string) => unknown;
}

export function createHostContext(deps: IHostContextDeps): {
  getHostRecordId: () => string | undefined;
  getHostEntityName: () => string | undefined;
  /** The host form's value for `name`; undefined when the form has no such column, no reader was given, or the probe throws. */
  getHostAttributeValue: (name: string) => unknown;
} {
  return {
    getHostRecordId: () => {
      try {
        const id = deps.readEntityId();
        if (typeof id === 'string' && id.length > 0) return deps.cleanGuid(id);
        // eslint-disable-next-line no-restricted-syntax -- a throwing host probe means no value; callers treat undefined as absent
      } catch {
        /* ignore */
      }
      return undefined;
    },
    getHostEntityName: () => {
      try {
        const name = deps.readEntityName();
        if (typeof name === 'string' && name.length > 0) return name;
        // eslint-disable-next-line no-restricted-syntax -- a throwing host probe means no value; callers treat undefined as absent
      } catch {
        /* ignore */
      }
      return undefined;
    },
    getHostAttributeValue: (name: string) => {
      try {
        return deps.readAttributeValue?.(name) ?? undefined;
        // eslint-disable-next-line no-restricted-syntax -- a throwing host probe means no value; callers treat undefined as absent
      } catch {
        /* ignore */
      }
      return undefined;
    },
  };
}
