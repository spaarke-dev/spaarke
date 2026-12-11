/**
 * Record-section hooks (ebilling-r1 task 200): collapse state and Refresh.
 *
 * Both live in `RecordSectionHost`, above `RecordSectionView`. A successful
 * refresh calls `onReloaded`; the host passes a reload counter to the view,
 * which re-reads its values in place with the shared `useRecordFieldValues`
 * `refresh({ silent: true })`. Nothing remounts, so focus, the toolbar and an
 * open popover are kept.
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
  REFRESH_TIMEOUT_MS,
  SUBGRID_ATTACH_ATTEMPTS,
  SUBGRID_ATTACH_INTERVAL_MS,
  SUBGRID_REFRESH_DEBOUNCE_MS,
  buildCollapseStorageKey,
  buildRefreshPath,
  isSafeRefreshPath,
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
        console.warn('[RecordSection] form data refresh failed', err)
      );
    }
  } catch (err) {
    console.warn('[RecordSection] form data refresh failed', err);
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
 * POST the refresh route through @spaarke/auth. 2xx → `ok`; an API 403 or 404
 * → `forbidden` (the finance routes deny with a uniform 404, so both mean "no
 * access" to the user); everything else (other statuses, network, auth
 * bootstrap or token failure) → `failed`. Details go to the console, never to
 * the UI.
 */
export async function postSectionRefresh(
  webApi: ComponentFramework.WebApi,
  relativePath: string
): Promise<SectionRefreshOutcome> {
  // A stalled network or auth step must not leave the button busy for ever:
  // after REFRESH_TIMEOUT_MS the call is aborted and reported as a failure.
  const controller = typeof AbortController === 'function' ? new AbortController() : undefined;
  let timer: number | undefined;
  const timeout = new Promise<never>((_resolve, reject) => {
    timer = window.setTimeout(() => {
      controller?.abort();
      reject(new Error(`refresh timed out after ${REFRESH_TIMEOUT_MS} ms`));
    }, REFRESH_TIMEOUT_MS);
  });
  try {
    await Promise.race([
      (async (): Promise<void> => {
        await ensureSectionAuth(webApi);
        await authenticatedFetch(relativePath, { method: 'POST', signal: controller?.signal });
      })(),
      timeout,
    ]);
    return 'ok';
  } catch (err) {
    if (isApiError(err) && (err.status === 403 || err.status === 404)) {
      console.warn(`[RecordSection] refresh refused (HTTP ${err.status})`);
      return 'forbidden';
    }
    console.warn('[RecordSection] refresh failed', err);
    return 'failed';
  } finally {
    window.clearTimeout(timer);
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
  /**
   * `refreshApiPath` template. Blank, or not a same-origin relative path (see
   * `isSafeRefreshPath`) → the hook is inert and returns `null`.
   */
  apiPathTemplate: string | undefined;
  /** Raw `refreshEntityPathMap` JSON. */
  entityPathMapJson: string | null;
  /** Subgrid control names from `refreshOnSubgrids`. */
  subgridNames: readonly string[];
  entityName: string;
  recordId: string;
  webApi: ComponentFramework.WebApi | undefined;
  /** Called when the stored values should be re-read: the host bumps a reload counter. */
  onReloaded: () => void;
}

export interface ISectionRefresh {
  busy: boolean;
  /** The form has unsaved changes: Refresh is unavailable. */
  dirty: boolean;
  /** A plain failure message, or `null`. */
  message: string | null;
  refresh: () => void;
}

export function useSectionRefresh(options: IUseSectionRefreshOptions): ISectionRefresh | null {
  const { apiPathTemplate, entityPathMapJson, subgridNames, entityName, recordId, webApi, onReloaded } = options;
  const template = apiPathTemplate && isSafeRefreshPath(apiPathTemplate) ? apiPathTemplate : undefined;
  const enabled = !!template && !!recordId;

  React.useEffect(() => {
    if (apiPathTemplate && !template) {
      console.warn(
        `[RecordSection] refreshApiPath ${JSON.stringify(apiPathTemplate)} is not a relative path starting with a single "/"; Refresh is off.`
      );
    }
  }, [apiPathTemplate, template]);

  const [busy, setBusy] = React.useState(false);
  const [dirty, setDirty] = React.useState<boolean>(() => (enabled ? isFormDirty() : false));
  const [message, setMessage] = React.useState<string | null>(null);

  const busyRef = React.useRef(false);
  // A refresh asked for while one is in flight runs once when it ends.
  const pendingRef = React.useRef(false);
  // A 2xx arrived while the form was dirty: re-read once the form is clean.
  const reloadPendingRef = React.useRef(false);
  // Bumped on a record change; an outcome from an older generation is ignored.
  const generationRef = React.useRef(0);
  const mountedRef = React.useRef(true);
  React.useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  // The latest inputs, read by the subgrid handler without re-subscribing.
  const latest = React.useRef({ template, entityPathMapJson, entityName, recordId, webApi, onReloaded });
  latest.current = { template, entityPathMapJson, entityName, recordId, webApi, onReloaded };

  // A different record: drop the busy state, the message and anything pending.
  React.useEffect(() => {
    generationRef.current += 1;
    busyRef.current = false;
    pendingRef.current = false;
    reloadPendingRef.current = false;
    setBusy(false);
    setMessage(null);
  }, [entityName, recordId]);

  const reloadNow = React.useCallback((): void => {
    reloadPendingRef.current = false;
    latest.current.onReloaded();
    refreshFormData();
  }, []);

  const refreshRef = React.useRef<() => void>(() => undefined);
  const refresh = React.useCallback((): void => {
    const current = latest.current;
    if (!current.template || !current.recordId || !current.webApi) return;
    if (busyRef.current) {
      pendingRef.current = true;
      return;
    }
    busyRef.current = true;
    setBusy(true);
    setMessage(null);

    const generation = generationRef.current;
    const path = buildRefreshPath(
      current.template,
      current.entityName,
      current.recordId,
      parseEntityPathMap(current.entityPathMapJson)
    );
    const webApi = current.webApi;
    // postSectionRefresh never rejects: every failure is an outcome.
    void (async (): Promise<void> => {
      const outcome = await postSectionRefresh(webApi, path);
      // Unmounted, or started for a previous record: nothing to update.
      if (!mountedRef.current || generation !== generationRef.current) return;
      busyRef.current = false;
      setBusy(false);
      setMessage(refreshMessageFor(outcome));
      if (outcome === 'ok') {
        // A re-read on a dirty form would show stored values over unsaved
        // edits, so it waits for the form to be clean (design note section 5).
        if (isFormDirty()) reloadPendingRef.current = true;
        else reloadNow();
      }
      if (pendingRef.current) {
        pendingRef.current = false;
        refreshRef.current();
      }
    })();
  }, [reloadNow]);
  refreshRef.current = refresh;

  // Dirty watch: the form exposes no dirty-change event a control can hook, so
  // re-read the in-memory flag on a short interval while Refresh is configured.
  // It also runs a re-read that a 2xx on a dirty form left pending.
  React.useEffect(() => {
    if (!enabled) return undefined;
    const tick = (): void => {
      const isDirty = isFormDirty();
      setDirty(isDirty);
      if (!isDirty && reloadPendingRef.current && !busyRef.current) reloadNow();
    };
    tick();
    const timer = window.setInterval(tick, DIRTY_POLL_MS);
    return () => window.clearInterval(timer);
  }, [enabled, reloadNow]);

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
          console.warn(`[RecordSection] subgrid "${name}" not found; auto-refresh is off for it.`);
        }
        return;
      }
      // The baseline is the count at attach time, as the replaced form script
      // did. Known limit: a lazily loaded subgrid reads 0 until it loads, so its
      // first load with rows triggers one recalculation (harmless: it writes
      // the same figures). Taking the baseline from the first load event
      // instead would swallow a real change, such as the first invoice added to
      // an empty matter. Only an unreadable count (-1) defers the baseline.
      const initial = readRowCount(subgrid);
      let lastCount: number | undefined = initial < 0 ? undefined : initial;
      const onLoad = (): void => {
        const count = readRowCount(subgrid);
        if (count < 0) return;
        if (lastCount === undefined) {
          lastCount = count;
          return;
        }
        // Only an actual row-count change triggers a refresh (prevents the
        // refresh -> subgrid reload -> refresh loop).
        if (count !== lastCount) {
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

// ─────────────────────────────────────────────────────────────────────────────
// Reload on change (task 206)
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Calls `onChange` when the bound `reloadOnChange` stamp (see `toReloadStamp`) changes from one non-null value to
 * another. The host passes its reload-counter bump, so the re-read is the same silent in-place read a successful Refresh
 * does; this hook fetches nothing itself.
 *
 *  - the first value seen (mount, or the first value after a record change) is only remembered: no double fetch on load;
 *  - an unchanged value (updateView runs often) does nothing;
 *  - `null` / absent (property not bound, or a transient empty value) does nothing and keeps the last value, so a gap
 *    does not turn the next real value into a "first" one;
 *  - a different record resets the baseline, so opening another record never reads as a change.
 */
export function useReloadOnChange(stamp: number | null | undefined, recordId: string, onChange: () => void): void {
  const lastRef = React.useRef<{ recordId: string; stamp: number | null }>({ recordId, stamp: null });
  React.useEffect(() => {
    const last = lastRef.current;
    if (last.recordId !== recordId) {
      lastRef.current = { recordId, stamp: typeof stamp === 'number' ? stamp : null };
      return undefined;
    }
    if (typeof stamp !== 'number') return undefined;
    lastRef.current = { recordId, stamp };
    if (last.stamp !== null && last.stamp !== stamp) onChange();
    return undefined;
  }, [stamp, recordId, onChange]);
}
