/**
 * record-targets - which record a deep link or a notification points at, and the ONE validation both go through
 * (spaarke-SPA-external-access-platform-r3 task 055; FR-07 link target, FR-08 feed item).
 *
 * Two inputs name a record, and neither is trusted:
 *
 *   - the page URL's `?record={type}:{id}` (a grant email, a Teams deep link). `type` must be one of
 *     {@link RECORD_LINK_TOKENS} and `id` a GUID, or the whole parameter is ignored (NFR-02). Task 036's email only writes
 *     `project`, `matter` and `workassignment`; the NFR-02 pattern also admits the other three entities the detail view
 *     can show (`document`, `invoice`, `servicerequest`).
 *   - a notification's `recordType`, which is an API ROUTE SEGMENT (`projects` | `matters` | `workassignments` |
 *     `invoices` | `servicerequests`; task 037), not an SPA route. {@link FEED_RECORD_TYPES} maps it to the detail view's entity.
 *
 * What comes out is a {@link RecordTarget}: an entity name the record view (`RecordTemplateModal`) knows and a lowercase GUID. It carries no
 * URL, host or scope, and it grants nothing: the detail view reads the record through the caller's own external-plane
 * token, and the server answers "denied" for a record outside the caller's set. A link can therefore only ever ASK to
 * open a record; it cannot widen what the caller may see.
 */

import { activeCustomerKeyForLinkOrNull, isCustomerKey } from '../../auth/backend-selection';

/** The record the shared opener should show. */
export interface RecordTarget {
  /** Logical name of a `RECORD_DETAIL_ENTITIES` entity. */
  entityName: string;
  /** Lowercase GUID. */
  recordId: string;
}

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function isGuid(value: unknown): value is string {
  return typeof value === 'string' && GUID.test(value);
}

/** `?record={type}` tokens -> detail entity. Exactly these; any other token means "no deep link". */
export const RECORD_LINK_TOKENS: Readonly<Record<string, string>> = {
  project: 'sprk_project',
  matter: 'sprk_matter',
  workassignment: 'sprk_workassignment',
  document: 'sprk_document',
  invoice: 'sprk_invoice',
  servicerequest: 'sprk_servicerequest',
  // R4 task 015 (owner Q-7): `?record=event:{id}` opens an event top-level (its entity's `read` is GET /events/{id}).
  event: 'sprk_event',
};

/**
 * A notification's `recordType` (route segment, task 037) -> detail entity. Exactly the five the feed can produce: the
 * server's `SegmentByEntity` is built from `ExternalMessageEndpoints.Roots` (projects, matters, workassignments, invoices,
 * servicerequests), and each has a detail view in `RECORD_DETAIL_ENTITIES`.
 */
export const FEED_RECORD_TYPES: Readonly<Record<string, string>> = {
  projects: 'sprk_project',
  matters: 'sprk_matter',
  workassignments: 'sprk_workassignment',
  invoices: 'sprk_invoice',
  servicerequests: 'sprk_servicerequest',
};

function own<T>(table: Readonly<Record<string, T>>, key: string): T | undefined {
  return Object.prototype.hasOwnProperty.call(table, key) ? table[key] : undefined;
}

/** Name of the query parameter a deep link uses. */
export const RECORD_PARAM = 'record';

/** True when the query string carries a `record` parameter at all (valid or not). */
export function hasRecordParam(search: string): boolean {
  try {
    return new URLSearchParams(search).has(RECORD_PARAM);
  } catch {
    return false;
  }
}

/**
 * The record a query string asks to open, or null. Null for: no parameter, more than one `record` parameter (ambiguous),
 * a value that is not exactly `{token}:{guid}`, an unknown token (case-sensitive) or a malformed GUID.
 */
export function parseRecordLink(search: string): RecordTarget | null {
  let values: string[];
  try {
    values = new URLSearchParams(search).getAll(RECORD_PARAM);
  } catch {
    return null;
  }
  if (values.length !== 1) return null;
  const value = values[0];
  const colon = value.indexOf(':');
  if (colon <= 0) return null;
  const entityName = own(RECORD_LINK_TOKENS, value.slice(0, colon));
  const recordId = value.slice(colon + 1);
  if (!entityName || !isGuid(recordId)) return null;
  return { entityName, recordId: recordId.toLowerCase() };
}

/**
 * The shareable link to a record: `{origin}{pathname}?[customer={key}&]record={token}:{id}` (R4 task 003, FR-04 Copy link;
 * the `customer` key is the one the grant email's link carries, #2693). It is the
 * inverse of {@link parseRecordLink}: the token is the record's own key in {@link RECORD_LINK_TOKENS} and the id its
 * lowercase GUID, so `parseRecordLink` of the link's query string gives back the same target. Null for an entity with no
 * token or an id that is not a GUID (never a link that the parser would ignore).
 *
 * Only the origin and the path of `base` are used: every other query parameter and the hash are dropped (the `customer`
 * key is added from the active backend, not copied from `base`), so the link
 * carries nothing but the record and the customer key (a link can only ask to open a record; it grants nothing).
 */
export function recordLinkFor(
  entityName: string,
  recordId: string,
  base: { origin: string; pathname: string },
  customerKey?: string | null
): string | null {
  const token = Object.keys(RECORD_LINK_TOKENS).find(key => RECORD_LINK_TOKENS[key] === entityName);
  if (!token || !isGuid(recordId)) return null;
  // The customer the link reopens under (#2693), as the grant email's link carries it: `?customer={key}&record=...`.
  // Omitted (`undefined`) it is the tab's active customer; `null` (or no active customer to name, e.g. a single-customer
  // deployment) leaves today's link exactly. A key, never a host or URL; one that is not a well-formed key is dropped.
  const key = customerKey === undefined ? activeCustomerKeyForLinkOrNull() : customerKey;
  const customer = key && isCustomerKey(key) ? `customer=${encodeURIComponent(key)}&` : '';
  return `${base.origin}${base.pathname}?${customer}${RECORD_PARAM}=${token}:${recordId.toLowerCase()}`;
}

/** The query string without its `record` parameter (every other parameter, e.g. `customer`, is kept as written). */
export function withoutRecordParam(search: string): string {
  const params = new URLSearchParams(search);
  params.delete(RECORD_PARAM);
  const rest = params.toString();
  return rest ? `?${rest}` : '';
}

/**
 * The query string that opens a record on the workspace: `search` with every `record` parameter replaced by exactly one
 * `record={token}:{id}` (every other parameter, e.g. `customer`, kept as written). Null for an entity with no token or an
 * id that is not a GUID, so a caller never builds a link that {@link parseRecordLink} would ignore. R4 D-53 (#3469):
 * the retired `/project/{id}` page redirects here, and so do the pages that used to link to it.
 */
export function recordSearchFor(search: string, entityName: string, recordId: string): string | null {
  const token = Object.keys(RECORD_LINK_TOKENS).find(key => RECORD_LINK_TOKENS[key] === entityName);
  if (!token || !isGuid(recordId)) return null;
  const rest = withoutRecordParam(search);
  return `${rest ? `${rest}&` : '?'}${RECORD_PARAM}=${token}:${recordId.toLowerCase()}`;
}

/** The workspace path that opens a record (`/?record={token}:{id}`), or null as {@link recordSearchFor}. */
export function recordPathFor(entityName: string, recordId: string): string | null {
  const search = recordSearchFor('', entityName, recordId);
  return search === null ? null : `/${search}`;
}

/** The query string of a root-relative path (`/?customer=a&record=b` -> `?customer=a&record=b`), or ''. */
export function searchOfPath(path: string): string {
  const hash = path.indexOf('#');
  const noHash = hash >= 0 ? path.slice(0, hash) : path;
  const q = noHash.indexOf('?');
  return q >= 0 ? noHash.slice(q) : '';
}

/** The pathname of a root-relative path (`/project/x?a=b#c` -> `/project/x`). */
function pathnameOfPath(path: string): string {
  const end = path.search(/[?#]/);
  return end >= 0 ? path.slice(0, end) : path;
}

/**
 * True for a pathname of the retired `/project/{segment}` route (any single segment, a trailing slash allowed). The route
 * redirects to the record view (`ProjectLinkRedirect`), which owns the whole URL: the deep link does not act on it.
 */
export function isProjectRoutePath(pathname: string): boolean {
  return /^\/project\/[^/]+\/?$/.test(pathname);
}

/**
 * True for a root-relative path that is an old `/project/{GUID}` link, with or without a query (R4 D-53): the one route
 * besides a `?record=` link that the Teams host restores, because navigating to it reaches `ProjectLinkRedirect`.
 * A segment that is not a GUID is not a project link.
 */
export function isProjectLinkPath(path: string): boolean {
  const pathname = pathnameOfPath(path);
  if (!isProjectRoutePath(pathname)) return false;
  return isGuid(pathname.split('/')[2]);
}

/** The record a feed item opens, or null when its `recordType` is not one of the five or its id is not a GUID. */
export function recordTargetOfFeedItem(item: { recordType: string; recordId: string }): RecordTarget | null {
  const entityName = own(FEED_RECORD_TYPES, item.recordType);
  if (!entityName || !isGuid(item.recordId)) return null;
  return { entityName, recordId: item.recordId.toLowerCase() };
}
