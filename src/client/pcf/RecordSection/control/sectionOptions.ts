/**
 * Record-section options — pure helpers for the opt-in section behaviour
 * (ebilling-r1 task 200): collapse persistence, the Refresh route and its
 * user-facing outcome text, and the subgrid-name list.
 *
 * No table or field name appears here: every value arrives from the manifest
 * properties a maker sets on the form (FR-12 rule of this control).
 *
 * @see projects/ebilling-r1/notes/200-record-section-pcf.md sections 3 to 5
 */

/** localStorage prefix for the per user / table / instance collapse choice. */
export const COLLAPSE_STORAGE_PREFIX = 'spaarke.recordSection.collapsed';

/** Debounce between a subgrid row-count change and the refresh POST. */
export const SUBGRID_REFRESH_DEBOUNCE_MS = 2000;

/** How often the dirty state of the form is re-read while Refresh is configured. */
export const DIRTY_POLL_MS = 1000;

/** Subgrid attach retries, as the form script did (10 x 500 ms). */
export const SUBGRID_ATTACH_ATTEMPTS = 10;
export const SUBGRID_ATTACH_INTERVAL_MS = 500;

/** A refresh call (auth plus POST) that has not settled by then is aborted and reported as a failure. */
export const REFRESH_TIMEOUT_MS = 60000;

/** Toolbar text. No status code or internal reason ever reaches the UI. */
export const REFRESH_TOOLTIP = 'Refresh';
export const REFRESH_DIRTY_TOOLTIP = 'Save your changes, then refresh';
export const REFRESH_FORBIDDEN_MESSAGE = "You can't refresh these figures.";
export const REFRESH_FAILED_MESSAGE = 'The figures could not be refreshed. Try again later.';

/** Result of one refresh POST. */
export type SectionRefreshOutcome = 'ok' | 'forbidden' | 'failed';

/** The message a non-ok outcome shows, or `null` for success. */
export function refreshMessageFor(outcome: SectionRefreshOutcome): string | null {
  if (outcome === 'forbidden') return REFRESH_FORBIDDEN_MESSAGE;
  if (outcome === 'failed') return REFRESH_FAILED_MESSAGE;
  return null;
}

/** Trimmed non-empty string, or `undefined`. */
export function nonBlank(value: string | null | undefined): string | undefined {
  return typeof value === 'string' && value.trim().length > 0 ? value.trim() : undefined;
}

/**
 * Parse the `refreshEntityPathMap` JSON (`{"<table>":"<route segment>"}`).
 * Anything malformed yields `{}`, so an unmapped table uses its logical name,
 * as the form script did. Non-string values are dropped.
 */
export function parseEntityPathMap(raw: string | null | undefined): Record<string, string> {
  const text = nonBlank(raw);
  if (!text) return {};
  try {
    const parsed: unknown = JSON.parse(text);
    if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) return {};
    const result: Record<string, string> = {};
    for (const [key, value] of Object.entries(parsed as Record<string, unknown>)) {
      if (typeof value === 'string' && value.trim().length > 0) result[key] = value.trim();
    }
    return result;
  } catch {
    return {};
  }
}

/**
 * `true` when the `refreshApiPath` template is a same-origin relative path: it
 * starts with exactly one "/" (so not "//host", "/\host", "http:" or
 * "https:"). Anything else counts as not configured: the bearer token must
 * only ever go to the BFF host.
 */
export function isSafeRefreshPath(template: string | null | undefined): boolean {
  return typeof template === 'string' && /^\/(?![/\\])/.test(template.trim()) && !/\s/.test(template.trim());
}

/**
 * Build the Refresh route from the template: `{entityPath}` from the map (or
 * the logical name when unmapped), `{entityId}` the record id without braces.
 * Both substitutions are URL-encoded, so neither can add a path segment or a
 * query. The result is RELATIVE; `authenticatedFetch` resolves it against the
 * BFF host.
 */
export function buildRefreshPath(
  template: string,
  entityName: string,
  recordId: string,
  entityPathMap: Record<string, string>
): string {
  const entityPath = Object.prototype.hasOwnProperty.call(entityPathMap, entityName)
    ? entityPathMap[entityName]
    : entityName;
  const entityId = recordId.replace(/[{}]/g, '');
  return template
    .split('{entityPath}')
    .join(encodeURIComponent(entityPath))
    .split('{entityId}')
    .join(encodeURIComponent(entityId));
}

/** Split the comma-separated `refreshOnSubgrids` value into control names. */
export function parseSubgridNames(raw: string | null | undefined): string[] {
  const text = nonBlank(raw);
  if (!text) return [];
  return text
    .split(',')
    .map(name => name.trim())
    .filter(name => name.length > 0);
}

/**
 * The `reloadOnChange` value as a comparable number: the epoch milliseconds of a DateAndTime value (PCF delivers a Date),
 * or `null` when the property is unbound, empty or not a valid date. A new Date object on every updateView with the same
 * instant gives the same stamp, so an unchanged column never looks changed.
 */
export function toReloadStamp(raw: unknown): number | null {
  if (raw === null || raw === undefined || raw === '') return null;
  const time = raw instanceof Date ? raw.getTime() : typeof raw === 'string' || typeof raw === 'number' ? new Date(raw).getTime() : NaN;
  return Number.isFinite(time) ? time : null;
}

/** `spaarke.recordSection.collapsed.{userId}.{entity}.{instance}` */
export function buildCollapseStorageKey(userId: string, entityName: string, instanceKey: string): string {
  const user = userId.replace(/[{}]/g, '').toLowerCase();
  return `${COLLAPSE_STORAGE_PREFIX}.${user}.${entityName}.${instanceKey}`;
}

/**
 * The stored collapse choice, or `fallback` when there is none or storage is
 * unavailable (private mode, blocked storage). Never throws.
 */
export function readStoredCollapsed(key: string, fallback: boolean): boolean {
  try {
    const stored = window.localStorage.getItem(key);
    if (stored === 'true') return true;
    if (stored === 'false') return false;
    return fallback;
  } catch {
    return fallback;
  }
}

/** Store the collapse choice. A storage failure (quota, blocked) is ignored. */
export function writeStoredCollapsed(key: string, collapsed: boolean): void {
  try {
    window.localStorage.setItem(key, collapsed ? 'true' : 'false');
  } catch {
    /* the choice just is not remembered */
  }
}

/** The `title` of a layoutJson string, if it parses and has one. Never throws. */
export function layoutTitle(layoutJson: string | null): string | undefined {
  const text = nonBlank(layoutJson);
  if (!text) return undefined;
  try {
    const parsed: unknown = JSON.parse(text);
    if (parsed !== null && typeof parsed === 'object' && 'title' in parsed) {
      const title = (parsed as { title?: unknown }).title;
      return typeof title === 'string' ? nonBlank(title) : undefined;
    }
  } catch {
    /* malformed layout: no title */
  }
  return undefined;
}
