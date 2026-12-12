/**
 * bookmarkService — the two bookmark gestures, both writing `sprk_type=pin`
 * `sprk_navitem` (spaarke-side-pane-navigation-history-r1 task 051, spec
 * FR-08 / OQ-7).
 *
 * `pinCurrentPage` — "Pin this page": one click, no typing. Derives the
 * current page's target via the shared
 * `navigatorCaptureService.deriveCapturedPage` (`Xrm.Utility.getPageContext()`:
 * `entityrecord` -> `etn`/`id`, `entitylist` -> `viewId`), then writes it via
 * `pinService.pin` with `sprk_source=Captured`.
 *
 * UAT fix #3: when the current page is NOT resolvable as a logical
 * entityrecord/entitylist target (a code/custom page, a dashboard, a
 * webresource, or an entitylist page with no selected view) — previously
 * `pinCurrentPage` just threw `"This page can't be pinned."`, so "Pin this
 * page" never worked on the SpaarkeAi/Email/Reconciliation code pages.
 * Instead, `deriveCapturedPage` falls back to the current TOP-WINDOW URL, which
 * is written as a `WebLink` bookmark (`navItemRepository.createWeblinkPinItem`,
 * `sprk_source=Captured`) with a MEANINGFUL display name (custom page name,
 * cleaned `document.title`, then hostname) rather than failing or falling back
 * to the bare domain.
 *
 * `addBookmark` — "+ Add bookmark": manual. Parses a pasted/typed string via
 * `urlParse.ts` and writes `sprk_source=Manual`: an MDA record URL becomes a
 * labeled record target, an MDA entitylist/view URL becomes a `viewid`
 * target, a non-Dataverse `http(s)` URL is stored raw
 * (`navItemRepository.createWeblinkPinItem`), and an unparseable non-URL
 * string throws {@link BookmarkError} with a friendly message — no row is
 * created.
 *
 * Both gestures REUSE the task-050 pin-write path (`pinService.pin` /
 * `navItemRepository.createPinItem`/`createWeblinkPinItem`) rather than
 * re-implementing `Xrm.WebApi` CRUD (CLAUDE.md §11) — this module's own
 * responsibility is mapping the TARGET (derived by the shared
 * `deriveCapturedPage`, or from a parsed URL) onto the existing create/dedupe
 * primitives.
 * Never writes `sprk_monitor` (project HARD MUST-NOT — every write here goes
 * through `pinService`/`navItemRepository`, whose only entity is
 * `sprk_navitem`).
 *
 * Dedupe: a `record`/`view` target IS deduped (via `pinService.pin`'s
 * find-before-create, same as the star gesture) — pinning/bookmarking a
 * target that is already pinned (by any gesture) reuses the existing row
 * rather than creating a duplicate. A `weblink` target has no stable
 * target-entity identity to dedupe on (two different pastes of the exact
 * same external URL are treated as two independent bookmarks, same as a
 * browser's own bookmark manager) — see `createWeblinkPinItem`'s own
 * docblock.
 *
 * @see urlParse.ts (task 051) — the pure MDA-URL-shape parser this module maps onto pin writes
 * @see pinService.ts (task 050) — the pin-write path both gestures reuse
 * @see navigatorCaptureService.ts — `deriveCapturedPage` / `resolveDisplayName`, the `getPageContext()` derivation `pinCurrentPage` reuses
 * @see PinnedTab.tsx (task 051) — renders the Bookmarks group, calls both exports here
 */

import { getXrm } from '@spaarke/ui-components';
import {
  NavItemPageType,
  NavItemSource,
  createWeblinkPinItem,
} from '@spaarke/ui-components/services/navigator/navItemRepository';
import {
  deriveCapturedPage,
  formatEntityFallbackLabel,
  resolveDisplayName,
} from '@spaarke/ui-components/services/navigator/navigatorCaptureService';
import { pin, type PinResult } from './pinService';
import { parseBookmarkInput } from './urlParse';

/**
 * Thrown by {@link pinCurrentPage} (current page not resolvable) and
 * {@link addBookmark} (input did not parse as a URL). Always carries a
 * friendly, render-safe `message` — `PinnedTab.tsx` shows it inline without
 * needing to inspect the error further.
 */
export class BookmarkError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'BookmarkError';
  }
}

export type BookmarkKind = 'record' | 'view' | 'weblink';

export interface AddBookmarkResult extends PinResult {
  kind: BookmarkKind;
}

// ---------------------------------------------------------------------------
// "Pin this page" — the target derivation lives in the shared
// `navigatorCaptureService.deriveCapturedPage`; this module only maps its
// result onto the pin-write primitives.
// ---------------------------------------------------------------------------

/**
 * "Pin this page" (task 051, spec FR-08; UAT fix #3): bookmark the CURRENT
 * page with no typing. Reads `getPageContext()` fresh (never a cached `Xrm` —
 * task-001 spike lesson). When the page resolves to a logical
 * entityrecord/entitylist target ({@link deriveCapturedPage}), writes a
 * `sprk_type=pin`, `sprk_source=Captured` `sprk_navitem` via the same
 * dedupe-before-create path the star gesture uses ({@link pin}). Otherwise
 * (a code/custom page, dashboard, webresource, or an entitylist page with no
 * selected view) falls back to capturing the current top-window URL as a
 * `WebLink` bookmark (`deriveCapturedPage` names it) — this is the ONLY case
 * where this function does not throw {@link BookmarkError}; it only throws when
 * even the top-window URL is unavailable (should not happen in a real browser).
 *
 * @param ownerId - Current user id (GUID, no braces) — `_ownerid_value`.
 */
export async function pinCurrentPage(ownerId: string): Promise<PinResult> {
  const xrm = getXrm(['webApi', 'pageContext']);
  const captured = deriveCapturedPage(xrm);
  if (!captured) {
    throw new BookmarkError("This page can't be pinned.");
  }

  if (captured.kind === 'target') {
    // When the host didn't preload `entityRecordName`, `deriveCapturedPage`
    // falls back to the generic entity label ("Document"/"Communication").
    // Resolve the real primary name in that case so the pin isn't labeled just
    // by its type (UAT feedback) — best-effort; resolveDisplayName falls
    // back to the same generic label on any failure.
    let displayName = captured.displayName;
    if (
      captured.pageType === NavItemPageType.EntityRecord &&
      displayName === formatEntityFallbackLabel(captured.targetLogicalName)
    ) {
      displayName = await resolveDisplayName(xrm, captured.targetLogicalName, captured.targetId);
    }
    return pin(ownerId, {
      targetLogicalName: captured.targetLogicalName,
      targetId: captured.targetId,
      pageType: captured.pageType,
      displayName,
      source: NavItemSource.Captured,
    });
  }

  const created = await createWeblinkPinItem({
    url: captured.url,
    displayName: captured.displayName,
    source: NavItemSource.Captured,
  });
  return { navItemId: created.id, created: true };
}

// ---------------------------------------------------------------------------
// "+ Add bookmark" — manual URL-parse target derivation
// ---------------------------------------------------------------------------

/**
 * Best-effort readable-name hint for an MDA-shaped URL that did NOT match
 * `urlParse.ts`'s `record`/`view` branches (e.g. a dashboard, custom-page, or
 * entitylist-without-`etn` deep link) — reads `pagetype`/`etn`/`name` off the
 * query string directly (this module's own concern, not `urlParse.ts`'s pure
 * target-SHAPE parser). Returns `null` when nothing recognizable is present,
 * so the caller falls through to the generic hostname+path fallback.
 */
function deriveMdaHintedName(url: URL): string | null {
  const params = url.searchParams;
  const pagetype = params.get('pagetype')?.trim();
  const etn = params.get('etn')?.trim().toLowerCase();
  const customPageName = params.get('name')?.trim();

  if (pagetype === 'custom' && customPageName) {
    return customPageName;
  }
  if (etn) {
    const label = formatEntityFallbackLabel(etn);
    return pagetype === 'entitylist' ? `${label} view` : label;
  }
  if (pagetype) {
    return pagetype.charAt(0).toUpperCase() + pagetype.slice(1);
  }
  return null;
}

/** First non-`.aspx`/`.html`-file path segment — a lightweight stand-in for "the meaningful part of the path" (e.g. `/kb/some-article` -> `kb`). Returns `null` when the path has none. */
function firstMeaningfulPathSegment(url: URL): string | null {
  const segments = url.pathname.split('/').filter(Boolean);
  return segments.find(segment => !/\.(aspx|html?)$/i.test(segment)) ?? null;
}

/**
 * "+ Add bookmark"'s raw-weblink display-name derivation (UAT fix #3 — was
 * previously just the bare hostname): an MDA-shaped URL gets a readable
 * name via {@link deriveMdaHintedName} (pagetype/etn/custom-page name); any
 * other URL gets `hostname` (+ ` / firstPathSegment` when the path carries
 * one meaningful segment, e.g. `example.com / kb`). Best-effort only — the
 * inline-rename affordance (UAT fix #4) is the fallback for anything still
 * unreadable.
 */
function deriveWeblinkBookmarkName(rawUrl: string): string {
  let url: URL;
  try {
    url = new URL(rawUrl);
  } catch {
    return rawUrl;
  }

  const hinted = deriveMdaHintedName(url);
  if (hinted) return hinted;

  const host = url.hostname || rawUrl;
  const segment = firstMeaningfulPathSegment(url);
  return segment ? `${host} / ${segment}` : host;
}

/**
 * "+ Add bookmark" (task 051, spec FR-08 / OQ-7): parse a pasted/typed
 * string via `urlParse.ts` and write a `sprk_type=pin`, `sprk_source=Manual`
 * `sprk_navitem`:
 *   - An MDA record URL -> a labeled `record` target (deduped via {@link pin}).
 *   - An MDA entitylist/view URL -> a `view` target keyed on `viewId`
 *     (deduped via {@link pin} when `etn` is present; created directly —
 *     no dedupe key — in the rare case a `viewid` URL omits `etn`).
 *   - Any other `http(s)` URL -> a raw `weblink`
 *     (`navItemRepository.createWeblinkPinItem` — no dedupe, see that
 *     function's docblock).
 *   - An unparseable non-URL string -> throws {@link BookmarkError} with the
 *     parser's friendly reason. No row is created.
 *
 * @param ownerId - Current user id (GUID, no braces) — `_ownerid_value`.
 * @param rawInput - The pasted/typed bookmark string.
 */
export async function addBookmark(ownerId: string, rawInput: string): Promise<AddBookmarkResult> {
  const parsed = parseBookmarkInput(rawInput);

  if (parsed.kind === 'reject') {
    throw new BookmarkError(parsed.reason);
  }

  if (parsed.kind === 'record') {
    const displayName = await resolveDisplayName(getXrm(), parsed.etn, parsed.id);
    const result = await pin(ownerId, {
      targetLogicalName: parsed.etn,
      targetId: parsed.id,
      pageType: parsed.pageType,
      displayName,
      source: NavItemSource.Manual,
    });
    return { ...result, kind: 'record' };
  }

  if (parsed.kind === 'view') {
    const displayName = parsed.etn ? `${formatEntityFallbackLabel(parsed.etn)} view` : 'Saved view';
    if (parsed.etn) {
      const result = await pin(ownerId, {
        targetLogicalName: parsed.etn,
        targetId: parsed.viewId,
        pageType: NavItemPageType.EntityList,
        displayName,
        source: NavItemSource.Manual,
      });
      return { ...result, kind: 'view' };
    }
    // A `viewid` URL without `etn` has no clean target-entity identity to
    // dedupe on (rare — real MDA entitylist links always pair `etn` with
    // `viewid`) — fall back to storing the raw MDA URL as a weblink (same
    // path as the true-weblink branch below); it still resolves and opens
    // correctly, just without a labeled logical target. `kind: 'weblink'`
    // here reflects what was actually persisted (`sprk_pagetype=WebLink`),
    // not the caller's `view`-shaped input.
    const created = await createWeblinkPinItem({
      url: rawInput.trim(),
      displayName,
      source: NavItemSource.Manual,
    });
    return { navItemId: created.id, created: true, kind: 'weblink' };
  }

  // weblink — no target identity to dedupe on (see createWeblinkPinItem docblock).
  const created = await createWeblinkPinItem({
    url: parsed.url,
    displayName: deriveWeblinkBookmarkName(parsed.url),
    source: NavItemSource.Manual,
  });
  return { navItemId: created.id, created: true, kind: 'weblink' };
}
