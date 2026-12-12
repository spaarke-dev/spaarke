/**
 * Side-pane lookup filters shared by wizard lookups (owner D-219, 2026-11-12: person lookups show active contacts only).
 */
import type { LookupOptions } from '../../types/serviceInterfaces';

/** FetchXML condition: an active contact (statecode 0). */
export const ACTIVE_CONTACT_CONDITION_XML = '<condition attribute="statecode" operator="eq" value="0"/>';

/** Limits a contact side pane to active contacts. */
export const ACTIVE_CONTACT_LOOKUP_FILTERS: NonNullable<LookupOptions['filters']> = [
  { entityLogicalName: 'contact', filterXml: `<filter>${ACTIVE_CONTACT_CONDITION_XML}</filter>` },
];

/**
 * An internal person who can take part in a Direct conversation (fm task 055): an enabled user who is not an application
 * user, other than the signed-in user. A convenience for the side pane only; the server applies the same rule when the
 * conversation is started (`POST /api/communications/threads/direct`).
 */
export const INTERNAL_USER_CONDITIONS_XML =
  '<condition attribute="isdisabled" operator="eq" value="0"/>' +
  '<condition attribute="applicationid" operator="null"/>' +
  '<condition attribute="systemuserid" operator="ne-userid"/>';

/** Limits a systemuser side pane to the people a Direct conversation can be started with. */
export const INTERNAL_USER_LOOKUP_FILTERS: NonNullable<LookupOptions['filters']> = [
  { entityLogicalName: 'systemuser', filterXml: `<filter>${INTERNAL_USER_CONDITIONS_XML}</filter>` },
];

/**
 * FetchXML condition: an event type a person may pick (rules engine Q-301-1, owner 2026-12-09). A `sprk_eventtype_ref` row the
 * rules catalog manages has `sprk_catalogkind` set (task 301's catalog sync); a hand-maintained row has it blank. Catalog rows
 * are the engine's, never offered in a picker.
 */
export const PICKABLE_EVENT_TYPE_CONDITION_XML = '<condition attribute="sprk_catalogkind" operator="null"/>';

/** The same rule as {@link PICKABLE_EVENT_TYPE_CONDITION_XML}, as an OData Web API `$filter` clause. */
export const PICKABLE_EVENT_TYPE_ODATA_FILTER = 'sprk_catalogkind eq null';

/** Limits a `sprk_eventtype_ref` side pane to the hand-maintained event types (no rules catalog rows). */
export const PICKABLE_EVENT_TYPE_LOOKUP_FILTERS: NonNullable<LookupOptions['filters']> = [
  { entityLogicalName: 'sprk_eventtype_ref', filterXml: `<filter>${PICKABLE_EVENT_TYPE_CONDITION_XML}</filter>` },
];
