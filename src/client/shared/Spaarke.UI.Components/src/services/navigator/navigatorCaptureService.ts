/**
 * navigatorCaptureService — Recent (Viewed) passive capture engine
 * (spaarke-side-pane-navigation-history-r1 task 030, spec FR-03).
 *
 * Re-adopts the recovered `contextService.ts` polling loop
 * (`notes/retired-sidepane-code/contextService.ts`,
 * `startContextChangeDetection`): a fixed-interval poll of
 * `Xrm.Utility.getPageContext()` that detects page changes with no
 * navigation-event API. The retired loop's `sessionStorage` capture sink is
 * replaced here with a `history` `sprk_navitem` upsert via
 * `navItemRepository.ts`.
 *
 * Task-001 spike lesson (do NOT re-litigate — see
 * `notes/task-001-spike-report.md`): **never cache the `Xrm` reference**.
 * Caching at mount made `getPageContext()` go stale after the first
 * navigation. Every tick re-acquires `Xrm` fresh via `getXrm()`
 * (`xrmContext.ts`'s 3-frame walk) — this loop holds no `Xrm` field, only a
 * small amount of derived state (`lastKey`) between ticks.
 *
 * Capture scope (implementation decision, task 030 — see completion note /
 * `notes/task-030-*.md` for the OQ-6 finding): only `pageType==='entityrecord'`
 * pages with both an entity name and id are written as history. `entitylist`,
 * `dashboard`, and `custom` pages (including custom pages — OQ-6) have no
 * single resolvable record target for a *history* row and are treated as
 * "no resolvable entity" (skip write; NO malformed row). This does not
 * foreclose custom-page/entitylist support for **pins/bookmarks** (FR-08,
 * task 051), which capture the current page explicitly on a user gesture
 * rather than via this passive poll — {@link deriveCapturedPage} is that wider
 * derivation (entitylist by `viewId`, web-link fallback), shared with
 * NavigatorPane's `bookmarkService`.
 *
 * The loop itself has NO dependency on pane visibility/collapse state — it is
 * a plain start/stop function, not a React hook, so the caller (the
 * persistent `SprkSidePaneHost`, `alwaysRender:true`) can start it once at
 * mount and it keeps running while the pane is collapsed (NFR-05).
 *
 * Retention (task 031, spec FR-05 / OQ-2): after a SUCCESSFUL history upsert
 * this tick, the loop prunes the same user's `history` rows older than
 * {@link HISTORY_RETENTION_DAYS} days via `navItemRepository.ts`'s
 * `deleteHistoryItemsOlderThan` — inline, no scheduled job, no plugin. Prune
 * only runs in the branch that just wrote a history row (never on a no-op
 * tick) and reuses the `xrm`/`ownerId` already resolved this tick rather than
 * re-acquiring. A prune failure is routed through `options.onError` exactly
 * like an upsert failure and never stops the poll (best-effort — retried on
 * the next successful capture write).
 *
 * @see projects/spaarke-side-pane-navigation-history-r1/notes/retired-sidepane-code/contextService.ts
 * @see navItemRepository.ts
 * @see src/client/shared/Spaarke.UI.Components/src/utils/xrmContext.ts
 */

import { getXrm, type XrmContext, type XrmUtility } from '../../utils/xrmContext';
import {
  NavItemPageType,
  bumpHistoryItem,
  createHistoryItem,
  deleteHistoryItemsOlderThan,
  findHistoryItem,
  normalizeGuid,
} from './navItemRepository';

// ---------------------------------------------------------------------------
// Constants
// ---------------------------------------------------------------------------

/** Default poll interval — task-001 spike observed every visit with no misses at 1.5s. */
export const DEFAULT_CAPTURE_POLL_INTERVAL_MS = 1_500;

/** Retention window (task 031, spec FR-05 / OQ-2) — history rows older than this are pruned on write. Pins never auto-expire. */
export const HISTORY_RETENTION_DAYS = 30;

const MS_PER_DAY = 24 * 60 * 60 * 1_000;

// ---------------------------------------------------------------------------
// Xrm.Utility.getPageContext() typing
// ---------------------------------------------------------------------------
//
// `xrmContext.ts`'s `XrmUtility` interface (task 010) does not declare
// `getPageContext` — it wasn't needed by that task's callers. Rather than
// widen the shared `XrmUtility` type for a single task-030 consumer (which
// would grow the shared surface every future PCF importer of `xrmContext.ts`
// picks up — ADR-022 "keep the shared surface slim"), this module declares
// the narrow extra shape it needs locally and casts at the boundary, mirroring
// how `contextService.ts` and `useFieldMetadata.ts` each define their own
// narrow Xrm subset rather than depending on one universal Xrm type.

interface PageContextInput {
  entityName?: string;
  entityId?: string;
  /** Best-effort display name, when the host preloaded it (read by {@link deriveCapturedPage}). */
  entityRecordName?: string;
  pageType?: 'entityrecord' | 'entitylist' | 'dashboard' | 'webresource' | 'custom';
  /** `entitylist` pages: the selected view (read by {@link deriveCapturedPage}). */
  viewId?: string;
  /** `custom` (code) pages: the page's unique name (read by {@link deriveCapturedPage}). */
  name?: string;
}

interface PageContextResult {
  input?: PageContextInput;
}

interface XrmUtilityWithPageContext {
  getPageContext?: () => PageContextResult;
}

// ---------------------------------------------------------------------------
// Types
// ---------------------------------------------------------------------------

/** The derived "current page" — recomputed every poll, never cached as authoritative. */
export interface DerivedCurrentPage {
  entityLogicalName: string;
  /** Normalized (no braces, lowercase). */
  entityId: string;
  /** One of {@link NavItemPageType}. Currently always `EntityRecord` (see module docblock). */
  pageType: number;
}

export interface NavigatorCaptureOptions {
  /** Poll interval in ms. Default {@link DEFAULT_CAPTURE_POLL_INTERVAL_MS}. */
  intervalMs?: number;
  /**
   * Fires whenever the derived current page changes — including the
   * transition TO `null` when the user leaves records (FR-03 negative case).
   * Does NOT fire on ticks where nothing changed.
   */
  onCurrentPageChange?: (page: DerivedCurrentPage | null) => void;
  /**
   * Fires when a history upsert (find/create/bump) fails. Non-fatal — the
   * loop keeps polling on the next tick; it does not retry the failed write.
   */
  onError?: (error: unknown) => void;
}

/** Returned by {@link startNavigatorCapture}; call to stop the poll and release the interval. */
export type StopNavigatorCapture = () => void;

/** A page that resolves to a logical `sprk_navitem` target — an `entityrecord` (by id) or an `entitylist` (by `viewId`). */
export interface CapturedPageTarget {
  kind: 'target';
  targetLogicalName: string;
  /** Normalized (no braces, lowercase) record id, or view id for an `entitylist` page. */
  targetId: string;
  /** {@link NavItemPageType}`.EntityRecord` or `.EntityList`. */
  pageType: number;
  displayName: string;
}

/** A page with no logical target (code/custom page, dashboard, webresource, ...) captured as its top-window URL. */
export interface CapturedPageWeblink {
  kind: 'weblink';
  url: string;
  displayName: string;
}

/** What {@link deriveCapturedPage} resolved the current page to. */
export type CapturedPage = CapturedPageTarget | CapturedPageWeblink;

// ---------------------------------------------------------------------------
// Page-context derivation
// ---------------------------------------------------------------------------

/**
 * Read `Xrm.Utility.getPageContext()` from a freshly-acquired `Xrm` and
 * derive the current page, scoped to resolvable `entityrecord` pages only
 * (see module docblock "Capture scope").
 *
 * Returns `undefined` (distinct from `null`) when `Xrm`/`getPageContext` is
 * simply unreachable this tick (host not ready, transient frame-walk miss) —
 * the caller treats that as "cannot observe this tick" and preserves the
 * last known state rather than flickering to "left the record". Returns
 * `null` when `getPageContext()` DID resolve and reports a non-record page
 * (dashboard/entitylist/custom) or an entityrecord with no id yet (e.g. an
 * unsaved new-record form) — a genuine "not on a resolvable record" signal.
 */
function derivePageFromXrm(xrm: XrmContext | undefined): DerivedCurrentPage | null | undefined {
  if (!xrm) return undefined;
  const utility = xrm.Utility as (XrmUtility & XrmUtilityWithPageContext) | undefined;
  if (!utility?.getPageContext) return undefined;

  const pageContext = utility.getPageContext();
  const input = pageContext?.input;
  if (!input) return null;

  // History scope is entityrecord only: entitylist/dashboard/custom/webresource, and an
  // unsaved/new record with no id yet, are "not on a resolvable record".
  const target = deriveTargetFromInput(input);
  if (!target || target.pageType !== NavItemPageType.EntityRecord) return null;

  return {
    entityLogicalName: target.targetLogicalName,
    entityId: target.targetId,
    pageType: target.pageType,
  };
}

/**
 * Resolve a `getPageContext()` input to a logical target: an `entityrecord` with
 * an entity name + id, or an `entitylist` with an entity name + `viewId`. Returns
 * `null` for everything else (dashboard/custom/webresource, an `entityrecord`
 * with no id yet, an `entitylist` with no selected view).
 */
function deriveTargetFromInput(input: PageContextInput): CapturedPageTarget | null {
  if (input.pageType === 'entityrecord' && input.entityName && input.entityId) {
    const label = input.entityRecordName?.trim();
    return {
      kind: 'target',
      targetLogicalName: input.entityName,
      targetId: normalizeGuid(input.entityId),
      pageType: NavItemPageType.EntityRecord,
      displayName: label && label.length > 0 ? label : formatEntityFallbackLabel(input.entityName),
    };
  }

  if (input.pageType === 'entitylist' && input.entityName && input.viewId) {
    return {
      kind: 'target',
      targetLogicalName: input.entityName,
      targetId: normalizeGuid(input.viewId),
      pageType: NavItemPageType.EntityList,
      displayName: `${formatEntityFallbackLabel(input.entityName)} view`,
    };
  }

  return null;
}

// ---------------------------------------------------------------------------
// Explicit-gesture ("Pin this page") derivation — entityrecord, entitylist, web-link
// ---------------------------------------------------------------------------

/** Known MDA/Power Platform chrome suffixes appended to `document.title` — stripped so the name reads as just the page's own name. */
const DOCUMENT_TITLE_SUFFIX = /\s*[-–]\s*(Microsoft Dynamics 365|Dynamics 365|Power Apps)\s*$/i;

/** Cleans `document.title` of MDA chrome suffixes. Returns `null` for a blank/unusable title. */
function cleanDocumentTitle(rawTitle: string): string | null {
  const trimmed = rawTitle.trim();
  if (!trimmed) return null;
  const stripped = trimmed.replace(DOCUMENT_TITLE_SUFFIX, '').trim();
  return stripped.length > 0 ? stripped : null;
}

/** `new URL(url).hostname`, falling back to the raw URL if that somehow throws. */
function safeHostname(url: string): string {
  try {
    const host = new URL(url).hostname;
    return host || url;
  } catch {
    return url;
  }
}

/**
 * The current page's TOP-WINDOW URL — a side pane runs in an iframe (ADR-006), so
 * `window.location.href` would only ever be the pane's own `webresource` URL, never
 * the host record/code-page URL the user wants to bookmark. Falls back to this
 * frame's own URL if `window.top` is cross-origin-inaccessible (defensive only —
 * the pane and its host are always same-origin in every real Dataverse deployment).
 */
function currentTopWindowUrl(): string {
  try {
    if (typeof window !== 'undefined' && window.top?.location.href) {
      return window.top.location.href;
    }
    // eslint-disable-next-line no-restricted-syntax -- a cross-origin top window throws on access; the fallback below is the handling
  } catch {
    // Cross-origin access denied — fall back to this frame's own URL below.
  }
  return typeof window !== 'undefined' ? window.location.href : '';
}

/**
 * Derive a MEANINGFUL display name for a web-link capture, in order:
 *   (a) the custom page's `name` from `getPageContext().input`, when the current
 *       page IS a custom page (`pageType === 'custom'`);
 *   (b) `document.title`, cleaned of MDA chrome suffixes;
 *   (c) the URL's hostname.
 * Never throws.
 */
function deriveWeblinkName(input: PageContextInput | undefined, url: string): string {
  const customPageName = input?.pageType === 'custom' ? input.name?.trim() : undefined;
  if (customPageName) return customPageName;

  const title = typeof document !== 'undefined' ? cleanDocumentTitle(document.title) : null;
  if (title) return title;

  return safeHostname(url);
}

/**
 * Derive what an explicit "Pin this page" gesture should capture from a
 * freshly-acquired `Xrm`'s `getPageContext()`. Wider than the passive history
 * loop's {@link derivePageFromXrm} (which deliberately resolves `entityrecord`
 * pages only — see the module docblock "Capture scope"):
 *   - `entityrecord` with an entity name + id -> a `target` (the same
 *     derivation the history loop uses);
 *   - `entitylist` with an entity name + `viewId` -> a `target` keyed on the view;
 *   - anything else (a code/custom page, dashboard, webresource, an unsaved
 *     record, an `entitylist` with no selected view) -> a `weblink` of the
 *     current top-window URL, named per {@link deriveWeblinkName};
 *   - `null` only when even the top-window URL is unavailable.
 *
 * Additive: the history loop ({@link startNavigatorCapture}) never calls this, so
 * what it captures is unchanged. Reads `getPageContext()` once and never caches `Xrm`.
 */
export function deriveCapturedPage(xrm: XrmContext | undefined): CapturedPage | null {
  const utility = xrm?.Utility as (XrmUtility & XrmUtilityWithPageContext) | undefined;
  const input = utility?.getPageContext?.().input;

  const target = input ? deriveTargetFromInput(input) : null;
  if (target) return target;

  const url = currentTopWindowUrl();
  if (!url) return null;
  return { kind: 'weblink', url, displayName: deriveWeblinkName(input, url) };
}

/** Stable dedupe key for a derived page, or `null` for "not on a record". */
function keyOf(page: DerivedCurrentPage | null): string | null {
  return page ? `${page.entityLogicalName}|${page.entityId}` : null;
}

// ---------------------------------------------------------------------------
// History upsert (dedupe + bump, FR-03)
// ---------------------------------------------------------------------------

/**
 * Resolve a best-effort display name for a freshly-sighted target via
 * `Xrm.Utility.getEntityMetadata` (`PrimaryNameAttribute`) + a `retrieveRecord`
 * of that attribute. Unlike `useSprkMemoRepository`'s hardcoded 6-entity
 * `PARENT_PRIMARY_NAME_FIELD` map (correct for its closed parent set), the
 * capture engine observes navigation across ANY entity the user visits, so a
 * static map cannot cover it — metadata discovery is the correct generalization.
 * Never throws: on any failure this falls back to a readable-but-generic
 * label so the write still succeeds (a slightly worse label is preferable to
 * a dropped history row).
 */
export async function resolveDisplayName(
  xrm: XrmContext | undefined,
  entityLogicalName: string,
  entityId: string
): Promise<string> {
  const fallback = formatEntityFallbackLabel(entityLogicalName);
  if (!xrm?.WebApi) return fallback;

  interface XrmUtilityWithEntityMetadata {
    getEntityMetadata?: (
      entityLogicalNameArg: string,
      attributes?: string[]
    ) => Promise<{ PrimaryNameAttribute?: string }>;
  }
  // Optional (falls back to a label): the nearest frame that has getEntityMetadata (task 081 round 5).
  const utility = getXrm('metadata')?.Utility as (XrmUtility & XrmUtilityWithEntityMetadata) | undefined;
  if (!utility?.getEntityMetadata) return fallback;

  try {
    const meta = await utility.getEntityMetadata(entityLogicalName);
    const primaryNameField = meta?.PrimaryNameAttribute;
    if (!primaryNameField) return fallback;

    const record = await xrm.WebApi.retrieveRecord(entityLogicalName, entityId, `?$select=${primaryNameField}`);
    const name = record?.[primaryNameField];
    return typeof name === 'string' && name.length > 0 ? name : fallback;
  } catch {
    return fallback;
  }
}

/** "sprk_matter" -> "Matter". Same shape as `contextService.ts`'s `getEntityDisplayName` fallback. */
export function formatEntityFallbackLabel(entityLogicalName: string): string {
  const stripped = entityLogicalName.replace(/^[a-z]+_/, '');
  if (!stripped) return entityLogicalName;
  return stripped.charAt(0).toUpperCase() + stripped.slice(1);
}

/**
 * Upsert a `history` `sprk_navitem` for a resolvable page (FR-03): dedupe by
 * target, bump `sprk_lastvisited`/`sprk_visitcount` on an existing row,
 * resolve + store `sprk_displayname` on first sighting.
 */
async function upsertHistoryItem(
  xrm: XrmContext | undefined,
  ownerId: string,
  page: DerivedCurrentPage
): Promise<void> {
  const existing = await findHistoryItem(ownerId, page.entityLogicalName, page.entityId);
  if (existing) {
    await bumpHistoryItem(existing.sprk_navitemid, (existing.sprk_visitcount ?? 0) + 1);
    return;
  }

  const displayName = await resolveDisplayName(xrm, page.entityLogicalName, page.entityId);
  await createHistoryItem({
    targetLogicalName: page.entityLogicalName,
    targetId: page.entityId,
    pageType: page.pageType,
    displayName,
  });
}

// ---------------------------------------------------------------------------
// Poll loop
// ---------------------------------------------------------------------------

/**
 * Start the Recent (Viewed) capture poll. Fires once immediately (so the
 * record the pane mounted on is captured without waiting a full interval),
 * then every `intervalMs`. Returns a stop function; call it on host unmount.
 *
 * The loop is intentionally independent of the pane's visibility/collapse
 * state (NFR-05) — start it once and it keeps polling regardless of whether
 * the caller is currently rendering anything.
 */
export function startNavigatorCapture(options: NavigatorCaptureOptions = {}): StopNavigatorCapture {
  const intervalMs = options.intervalMs ?? DEFAULT_CAPTURE_POLL_INTERVAL_MS;
  let lastKey: string | null = null;
  let stopped = false;
  let inFlight = false;

  const tick = async (): Promise<void> => {
    if (stopped || inFlight) return;
    inFlight = true;
    try {
      // Task-001 spike lesson #1: re-acquire Xrm fresh EVERY tick — never cache.
      // WebApi (history writes), getGlobalContext (owner) and getPageContext (current page);
      // the optional record-name lookup asks for 'metadata' itself (task 081 round 5).
      const xrm = getXrm(['webApi', 'utility', 'pageContext']);
      const page = derivePageFromXrm(xrm);

      if (page === undefined) return; // Xrm/getPageContext unreachable this tick — preserve last known state

      const currentKey = keyOf(page);
      if (currentKey === lastKey) return; // no change

      lastKey = currentKey;
      options.onCurrentPageChange?.(page);

      if (!page) return; // left records (or unresolved) — do not write

      const globalContext = xrm?.Utility?.getGlobalContext();
      const ownerId = globalContext?.userSettings?.userId;
      if (!ownerId) return; // cannot scope the write to the current user — skip rather than write unowned/malformed

      try {
        await upsertHistoryItem(xrm, ownerId, page);
      } catch (err) {
        options.onError?.(err);
        return; // upsert failed — no history write occurred this tick, so nothing to prune
      }

      // Retention (task 031): only reached after a SUCCESSFUL history write this
      // tick — never on a no-op tick. Reuses the `xrm`/`ownerId` already resolved
      // above. Best-effort: a prune failure is routed through `options.onError`
      // exactly like an upsert failure and must not stop the poll.
      try {
        const cutoff = new Date(Date.now() - HISTORY_RETENTION_DAYS * MS_PER_DAY);
        await deleteHistoryItemsOlderThan(ownerId, cutoff);
      } catch (err) {
        options.onError?.(err);
      }
    } finally {
      inFlight = false;
    }
  };

  void tick();
  const intervalId = setInterval(() => {
    void tick();
  }, intervalMs);

  return () => {
    stopped = true;
    clearInterval(intervalId);
  };
}
