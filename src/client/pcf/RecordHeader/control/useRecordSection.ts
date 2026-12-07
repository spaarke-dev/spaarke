/**
 * Record-section hooks (ebilling-r1 task 200): collapse state and Refresh.
 *
 * Both live in `RecordHeaderHost`, ABOVE the re-keyed `RecordHeaderView`, so a
 * successful refresh can re-read the values by re-keying the view (the shared
 * `useRecordHeaderFields` reads once and re-reads only on remount, by design)
 * without losing the collapse state, the busy state or a failure message.
 *
 * Both are inert unless configured: no collapse prop without `collapsible`, no
 * timers, no auth and no Xrm access without `refreshApiPath`.
 *
 * Refresh ports `sprk_subgrid_parent_rollup.js`: the same route template and
 * entity-path map, the subgrid row-count watch, a debounce, and the stop on
 * unmount. The difference is the outcome is shown to the user, and the
 * call goes through @spaarke/auth `authenticatedFetch` (ADR-028).
 *
 * React 16/17 safe: useState / useEffect / useCallback / useRef only.
 */

import * as React from 'react';
import { authenticatedFetch, isApiError } from '@spaarke/auth';
import { getXrm } from '@spaarke/ui-components/dist/utils/xrmContext';
import { ensureSectionAuth } from './authInit';
import {
  DIRTY_POLL_MS,
  SUBGRID_ATTACH_ATTEMPTS,
  SUBGRID_ATTACH_INTERVAL_MS,
  SUBGRID_REFRESH_DEBOUNCE_MS,
  buildCollapseStorageKey,
  buildRefreshPath,
  parseEntityPathMap,
  readStoredCollapsed,
  refreshMessageFor,
  writeStoredCollapsed,
  type SectionRefreshOutcome,
} from './sectionOptions';

// ─────────────────────────────────────────────────────────────────────────────
// Form access (structural; `Xrm.Page` is the form the control sits on)
// ─────────────────────────────────────────────────────────────────────────────

interface ISubgridLike {
  getGrid?(): { getTotalRecordCount?(): number } | null | undefined;
  addOnLoad?(handler: () => void): void;
  removeOnLoad?(handler: () => void): void;
}

interface IFormPageLike {
  data?: {
    entity?: { getIsDirty?(): boolean };
    refresh?(save: boolean): Promise<unknown> | void;
  };
  getControl?(name: string): unknown;
}

function getFormPage(): IFormPageLike | null {
  try {
    return (getXrm('page')?.Page as unknown as IFormPageLike | undefined) ?? null;
  } catch {
    return null;
  }
}

/** `true` when the host form has unsaved changes. Unknown counts as clean. */
export function isFormDirty(): boolean {
  try {
    return getFormPage()?.data?.entity?.getIsDirty?.() === true;
  } catch {
    return false;
  }
}

/** `formContext.data.refresh(false)`, never throwing. */
function refreshFormData(): void {
  try {
    const result = getFormPage()?.data?.refresh?.(false);
    if (result && typeof (result as Promise<unknown>).then === 'function') {
      void (result as Promise<unknown>).catch((err: unknown) =>
        console.warn('[RecordHeader] form data refresh failed', err)
      );
    }
  } catch (err) {
    console.warn('[RecordHeader] form data refresh failed', err);
  }
}

function readRowCount(subgrid: ISubgridLike): number {
  try {
    const count = subgrid.getGrid?.()?.getTotalRecordCount?.();
    return typeof count === 'number' ? count : -1;
  } catch {
    return -1;
  }
}

// ─────────────────────────────────────────────────────────────────────────────
// Refresh POST
// ─────────────────────────────────────────────────────────────────────────────

/**
 * POST the refresh route through @spaarke/auth. 2xx → `ok`; an API 403 →
 * `forbidden`; everything else (other statuses, network, auth bootstrap or
 * token failure) → `failed`. Details go to the console, never to the UI.
 */
export async function postSectionRefresh(
  webApi: ComponentFramework.WebApi,
  relativePath: string
): Promise<SectionRefreshOutcome> {
  try {
    await ensureSectionAuth(webApi);
    await authenticatedFetch(relativePath, { method: 'POST' });
    return 'ok';
  } catch (err) {
    if (isApiError(err) && err.status === 403) return 'forbidden';
    console.warn('[RecordHeader] refresh failed', err);
    return 'failed';
  }
}

// ─────────────────────────────────────────────────────────────────────────────
// Collapse
// ─────────────────────────────────────────────────────────────────────────────

export interface IUseSectionCollapseOptions {
  /** `collapsible` manifest property. When false the hook returns `null`. */
  enabled: boolean;
  /** `initiallyCollapsed` — the state when nothing is stored. */
  initiallyCollapsed: boolean;
  userId: string;
  entityName: string;
  /** `sectionKey`, else the title: the instance part of the storage key. */
  instanceKey: string;
}

export interface ISectionCollapse {
  collapsed: boolean;
  onToggle: () => void;
}

export function useSectionCollapse(options: IUseSectionCollapseOptions): ISectionCollapse | null {
  const { enabled, initiallyCollapsed, userId, entityName, instanceKey } = options;
  const storageKey = buildCollapseStorageKey(userId, entityName, instanceKey);
  const [collapsed, setCollapsed] = React.useState<boolean>(() =>
    enabled ? readStoredCollapsed(storageKey, initiallyCollapsed) : false
  );

  const onToggle = React.useCallback(() => {
    setCollapsed(previous => {
      const next = !previous;
      writeStoredCollapsed(storageKey, next);
      return next;
    });
  }, [storageKey]);

  return enabled ? { collapsed, onToggle } : null;
}

// ─────────────────────────────────────────────────────────────────────────────
// Refresh
// ─────────────────────────────────────────────────────────────────────────────

export interface IUseSectionRefreshOptions {
  /** `refreshApiPath` template. Blank → the hook is inert and returns `null`. */
  apiPathTemplate: string | undefined;
  /** Raw `refreshEntityPathMap` JSON. */
  entityPathMapJson: string | null;
  /** Subgrid control names from `refreshOnSubgrids`. */
  subgridNames: readonly string[];
  entityName: string;
  recordId: string;
  webApi: ComponentFramework.WebApi | undefined;
  /** Called after a 2xx on a clean form: the host re-keys the field view. */
  onReloaded: () => void;
}

export interface ISectionRefresh {
  busy: boolean;
  /** The form has unsaved changes: Refresh is disabled. */
  dirty: boolean;
  /** A plain failure message, or `null`. */
  message: string | null;
  refresh: () => void;
}

export function useSectionRefresh(options: IUseSectionRefreshOptions): ISectionRefresh | null {
  const { apiPathTemplate, entityPathMapJson, subgridNames, entityName, recordId, webApi, onReloaded } = options;
  const enabled = !!apiPathTemplate && !!recordId;

  const [busy, setBusy] = React.useState(false);
  const [dirty, setDirty] = React.useState<boolean>(() => (enabled ? isFormDirty() : false));
  const [message, setMessage] = React.useState<string | null>(null);

  const busyRef = React.useRef(false);
  const mountedRef = React.useRef(true);
  React.useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  // The latest inputs, read by the subgrid handler without re-subscribing.
  const latest = React.useRef({ apiPathTemplate, entityPathMapJson, entityName, recordId, webApi, onReloaded });
  latest.current = { apiPathTemplate, entityPathMapJson, entityName, recordId, webApi, onReloaded };

  const refresh = React.useCallback((): void => {
    const current = latest.current;
    if (!current.apiPathTemplate || !current.recordId || !current.webApi) return;
    if (busyRef.current) return;
    busyRef.current = true;
    setBusy(true);
    setMessage(null);

    const path = buildRefreshPath(
      current.apiPathTemplate,
      current.entityName,
      current.recordId,
      parseEntityPathMap(current.entityPathMapJson)
    );
    const webApi = current.webApi;
    // postSectionRefresh never rejects: every failure is an outcome.
    void (async (): Promise<void> => {
      const outcome = await postSectionRefresh(webApi, path);
      busyRef.current = false;
      if (!mountedRef.current) return;
      setBusy(false);
      setMessage(refreshMessageFor(outcome));
      // A re-read on a dirty form would show stored values over staged edits,
      // so a 2xx re-reads only when the form is clean (design note section 5).
      if (outcome === 'ok' && !isFormDirty()) {
        latest.current.onReloaded();
        refreshFormData();
      }
    })();
  }, []);

  // Dirty watch: the form exposes no dirty-change event a control can hook, so
  // re-read the in-memory flag on a short interval while Refresh is configured.
  React.useEffect(() => {
    if (!enabled) return undefined;
    setDirty(isFormDirty());
    const timer = window.setInterval(() => setDirty(isFormDirty()), DIRTY_POLL_MS);
    return () => window.clearInterval(timer);
  }, [enabled]);

  // Subgrid row-count watch (ports the form script's onLoad handler).
  const subgridKey = subgridNames.join(',');
  React.useEffect(() => {
    if (!enabled || subgridKey.length === 0) return undefined;
    const names = subgridKey.split(',');
    const timers: number[] = [];
    const detach: (() => void)[] = [];
    let debounce: number | undefined;
    let stopped = false;

    const schedule = (): void => {
      if (debounce !== undefined) window.clearTimeout(debounce);
      debounce = window.setTimeout(() => {
        debounce = undefined;
        if (!stopped) refresh();
      }, SUBGRID_REFRESH_DEBOUNCE_MS);
    };

    const attach = (name: string, attempt: number): void => {
      if (stopped) return;
      const subgrid = getFormPage()?.getControl?.(name) as ISubgridLike | null | undefined;
      if (!subgrid || typeof subgrid.addOnLoad !== 'function') {
        if (attempt < SUBGRID_ATTACH_ATTEMPTS) {
          timers.push(window.setTimeout(() => attach(name, attempt + 1), SUBGRID_ATTACH_INTERVAL_MS));
        } else {
          console.warn(`[RecordHeader] subgrid "${name}" not found; auto-refresh is off for it.`);
        }
        return;
      }
      let lastCount = readRowCount(subgrid);
      const onLoad = (): void => {
        const count = readRowCount(subgrid);
        // Only an actual row-count change triggers a refresh (prevents the
        // refresh -> subgrid reload -> refresh loop).
        if (count >= 0 && count !== lastCount) {
          lastCount = count;
          schedule();
        }
      };
      subgrid.addOnLoad(onLoad);
      detach.push(() => {
        try {
          subgrid.removeOnLoad?.(onLoad);
        } catch {
          /* the form is going away */
        }
      });
    };

    names.forEach(name => attach(name, 0));

    return () => {
      stopped = true;
      timers.forEach(t => window.clearTimeout(t));
      if (debounce !== undefined) window.clearTimeout(debounce);
      detach.forEach(fn => fn());
    };
  }, [enabled, subgridKey, refresh]);

  return enabled ? { busy, dirty, message, refresh } : null;
}
