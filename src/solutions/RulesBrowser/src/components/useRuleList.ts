/**
 * The list state of the rules browser (task 606): the first page for a set of filters, then further pages as the person scrolls
 * (ADR-051: no pager; the bottom sentinel calls `loadMore`).
 *
 * - A change of filters abandons the request in flight and starts again at skip 0.
 * - `hasMore` is `loaded < total`: the server reports `total` across all pages, so the page-fullness fallback is not needed.
 * - Facets are kept from the latest page: they cover the whole release and do not change with the filters.
 * - A later page that answers for another release (the release was applied while the person scrolled; the response carries `releaseId` and
 *   `contentHash`) is not appended to the old list: the list restarts from skip 0.
 */

import * as React from 'react';
import type { ApiFailure } from '../../../_ebilling-shared/apiFailure';
import { ABORTED_STATUS, PAGE_SIZE, type RuleFacets, type RuleFilters, type RuleSummary, type RulesBrowserApi, type RulesPage } from '../services/rulesBrowserApi';

export interface RuleListState {
  items: RuleSummary[];
  total: number;
  facets: RuleFacets | null;
  releaseId: string | null;
  versionLabel: string | null;
  /** The first page of the current filters is loading. */
  loading: boolean;
  /** A further page is loading. */
  loadingMore: boolean;
  failure: ApiFailure | null;
  /** A later page failed: the rules already loaded stay, and `retryMore` asks for that page again. */
  moreFailure: ApiFailure | null;
  hasMore: boolean;
  loadMore: () => void;
  retryMore: () => void;
  reload: () => void;
}

const keyOf = (r: RuleSummary): string => `${r.ruleKey}\u0000${r.version}`;

export function useRuleList(api: RulesBrowserApi, filters: RuleFilters): RuleListState {
  const [items, setItems] = React.useState<RuleSummary[]>([]);
  const [total, setTotal] = React.useState(0);
  const [facets, setFacets] = React.useState<RuleFacets | null>(null);
  const [page, setPage] = React.useState<{ releaseId: string; contentHash: string; versionLabel: string | null } | null>(null);
  const [loading, setLoading] = React.useState(true);
  const [loadingMore, setLoadingMore] = React.useState(false);
  const [failure, setFailure] = React.useState<ApiFailure | null>(null);
  const [moreFailure, setMoreFailure] = React.useState<ApiFailure | null>(null);
  const [attempt, setAttempt] = React.useState(0);

  // The request in flight (first page or a later one), so a newer one can abandon it.
  const inFlight = React.useRef<AbortController | null>(null);
  const loadedRef = React.useRef(0);
  const pageRef = React.useRef(page);
  pageRef.current = page;
  const filtersRef = React.useRef(filters);
  filtersRef.current = filters;
  const filtersKey = JSON.stringify([filters.jurisdiction, filters.ipType, filters.ruleType, filters.trigger, filters.stage, filters.q]);

  const apply = React.useCallback((value: RulesPage, replace: boolean): void => {
    setFacets(value.facets);
    setPage({ releaseId: value.releaseId, contentHash: value.contentHash, versionLabel: value.versionLabel });
    setTotal(value.total);
    setItems(prev => {
      if (replace) {
        loadedRef.current = value.items.length;
        return value.items;
      }
      const seen = new Set(prev.map(keyOf));
      const next = [...prev, ...value.items.filter(r => !seen.has(keyOf(r)))];
      loadedRef.current = next.length;
      return next;
    });
  }, []);

  // First page: on mount, on a change of filters, and on reload.
  React.useEffect(() => {
    inFlight.current?.abort();
    const ctrl = new AbortController();
    inFlight.current = ctrl;
    setLoading(true);
    setLoadingMore(false);
    setFailure(null);
    setMoreFailure(null);
    void api.listRules(filtersRef.current, 0, PAGE_SIZE, ctrl.signal).then(result => {
      if (ctrl.signal.aborted) return;
      if (result.ok) {
        apply(result.value, true);
      } else if (result.failure.status !== ABORTED_STATUS) {
        setItems([]);
        setTotal(0);
        loadedRef.current = 0;
        setFailure(result.failure);
      }
      setLoading(false);
    });
    return () => ctrl.abort();
  }, [api, filtersKey, attempt, apply]);

  const loadMore = React.useCallback((): void => {
    if (loading || loadingMore || failure !== null || moreFailure !== null || loadedRef.current >= total) return;
    const ctrl = new AbortController();
    inFlight.current = ctrl;
    const skip = loadedRef.current;
    const before = pageRef.current;
    setLoadingMore(true);
    void api.listRules(filtersRef.current, skip, PAGE_SIZE, ctrl.signal).then(result => {
      if (ctrl.signal.aborted) return;
      setLoadingMore(false);
      if (!result.ok) {
        if (result.failure.status !== ABORTED_STATUS) setMoreFailure(result.failure);
        return;
      }
      if (before && (result.value.releaseId !== before.releaseId || result.value.contentHash !== before.contentHash)) {
        // The release changed under the scroll: start again rather than mix two releases in one list.
        setAttempt(a => a + 1);
        return;
      }
      apply(result.value, false);
    });
  }, [api, loading, loadingMore, failure, moreFailure, total, apply]);

  const retryMore = React.useCallback((): void => setMoreFailure(null), []);

  const reload = React.useCallback((): void => setAttempt(a => a + 1), []);

  return {
    items,
    total,
    facets,
    releaseId: page?.releaseId ?? null,
    versionLabel: page?.versionLabel ?? null,
    loading,
    loadingMore,
    failure,
    moreFailure,
    hasMore: items.length < total,
    loadMore,
    retryMore,
    reload,
  };
}

/** `value`, but only after it has stopped changing for `delayMs` (the search box). */
export function useDebouncedValue<T>(value: T, delayMs: number): T {
  const [debounced, setDebounced] = React.useState(value);
  React.useEffect(() => {
    const id = setTimeout(() => setDebounced(value), delayMs);
    return () => clearTimeout(id);
  }, [value, delayMs]);
  return debounced;
}
