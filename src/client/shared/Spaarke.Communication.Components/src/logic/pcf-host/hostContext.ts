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

/**
 * What each Communication* PCF renders is decided from the host form (entity name + record id) by the resolvers
 * below (#3096; before this they were copied between the PCFs' own `hostContext.ts` files). They are pure, so the
 * placement logic is testable without Xrm, auth or webAPI. The thread-id controls (`CommunicationTimeline`,
 * `CommunicationMessageActions`) use `resolveThreadId` / `resolveThreadIsPrivate`; the regarding-mode controls
 * (`CommunicationTimelineRegarding`, `CommunicationConversationPanel`) use `resolveRegardingContext`.
 */

/**
 * The 11 ADR-024 regarding-family entities, mirroring `RegardingFieldMap.All` (BFF,
 * `Sprk.Bff.Api/Services/Communication/Engine/RegardingFieldMap.cs`, the single source of truth). Kept as a
 * placement guard: a control placed on an unsupported entity renders an "unavailable" notice instead of guessing at
 * a regarding target the by-regarding endpoint does not support.
 */
export const REGARDING_FAMILY_ENTITIES: readonly string[] = [
  'sprk_matter',
  'sprk_project',
  'sprk_invoice',
  'sprk_servicerequest',
  'sprk_workassignment',
  'sprk_event',
  'sprk_budget',
  'sprk_analysis',
  'sprk_organization',
  'account',
  'contact',
];

export interface RegardingContext {
  entityType: string;
  id: string;
}

/**
 * The `(entityType, id)` regarding target for a control placed on a regarding-family form: the host record itself
 * IS the target (no lookup indirection). Undefined when either value is missing or the entity is not in the family.
 */
export function resolveRegardingContext(
  hostEntityName: string | undefined,
  hostRecordId: string | undefined
): RegardingContext | undefined {
  if (!hostEntityName || !hostRecordId) return undefined;
  if (!REGARDING_FAMILY_ENTITIES.includes(hostEntityName)) return undefined;
  return { entityType: hostEntityName, id: hostRecordId };
}

/**
 * The `sprk_communicationthread` id a thread-id control renders, given the host form's entity and (when placed on
 * `sprk_communication`) the record's thread lookup. Undefined for any other placement (the caller renders an
 * "unavailable" notice) and until the lookup value has loaded.
 */
export function resolveThreadId(
  hostEntityName: string | undefined,
  hostRecordId: string | undefined,
  threadLookupId: string | null | undefined
): string | undefined {
  // `sprk_communicationthread` — the record IS the thread; render it directly.
  if (hostEntityName === 'sprk_communicationthread') {
    return hostRecordId;
  }

  // `sprk_communication` — render the thread the `_sprk_communicationthread_value` lookup points at (undefined
  // until that lookup value has loaded, or if the record has no thread).
  if (hostEntityName === 'sprk_communication') {
    return threadLookupId ?? undefined;
  }

  return undefined;
}

/** `sprk_communicationthread.sprk_privacystate` choice int for Private (Open = 100000000). */
export const THREAD_PRIVACY_PRIVATE = 100000001;

/**
 * Is the rendered thread KNOWN to be Private (task 068; owner 2026-10-14)? Only the `sprk_communicationthread`
 * placement can know it without a Dataverse read: the thread form's own `sprk_privacystate` value (already
 * loaded on the form; `undefined` when the form does not carry it). On the `sprk_communication` placement the
 * thread's privacy is not known here, so the compose box stays unlocked and the BFF floor (task 065) covers it.
 */
export function resolveThreadIsPrivate(hostEntityName: string | undefined, threadPrivacyState: unknown): boolean {
  return hostEntityName === 'sprk_communicationthread' && threadPrivacyState === THREAD_PRIVACY_PRIVATE;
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
