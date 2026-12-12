/**
 * cachingDataverseClient — a session-scoped read cache in front of an `IDataverseClient` (D-59, #3813).
 *
 * Every list tab opens with three BFF calls in series, about a second each: the grid configuration record, the entity
 * metadata, then the row fetch. The first two do not change within a session, so a revisit to a tab re-read them for
 * nothing. This wrapper keeps those two, and only those two:
 *
 *   - `retrieveRecord` for entity `sprk_gridconfiguration` — keyed by the lower-cased id and the selected columns;
 *   - `retrieveEntityMetadata` — keyed by the entity and the sorted attribute list (or none).
 *
 * Everything else passes straight through to the wrapped client: `retrieveMultipleRecords` (the row data — never cached),
 * every other `retrieveRecord` entity, and the saved-query reads. Nothing here writes; the contract has no writes.
 *
 * The Promise is cached, not the value, so callers arriving while a request is in flight share it. A rejected Promise is
 * evicted, so a failure is never cached and the next call retries. Each caller gets its own copy of the value, so one
 * caller mutating a result cannot change what the next caller sees.
 *
 * Scope: in memory, per wrapper instance, so it ends with the page (a reload, which is also what sign-in and sign-out
 * do here). `gridDataverseClient.ts` creates one wrapper per active backend (plane, customer, host and scope), so a
 * different backend never shares an entry, and calls {@link CachingDataverseClient.clear} on sign-out.
 *
 * Sibling: `XrmDataverseClient` (shared lib, `XrmDataverseClient.ts`, "Entity metadata cache") already keeps a metadata
 * Promise cache for the model-driven host, with the same key rules (entity + trimmed, de-duplicated, sorted attributes).
 * This one lives in the SPA adapter instead because it also caches the grid configuration record, which has no sibling,
 * and so that the change touches no shared-lib file. Keep the two normalisations in step.
 *
 * §11: Existing — `BffDataverseClient` documents "implementations SHOULD cache aggressively" but caches nothing itself,
 * and the shared DataGrid must not change. Extension — a delegating wrapper in the SPA adapter is the smallest place that
 * owns the session. Cost of doing nothing — about 2 s of every list-tab switch.
 */

import type {
  EntityMetadata,
  FetchMultipleResult,
  IDataverseClient,
  SavedQueryResult,
  SavedQuerySummary,
} from '@spaarke/ui-components/services/IDataverseClient';

/** The one entity whose single-record reads are cached: the grid configuration (immutable within a session). */
const GRID_CONFIGURATION_ENTITY = 'sprk_gridconfiguration';

/** A value copy, so a caller that mutates a result cannot change what a later caller gets from the cache. */
function copyOf<T>(value: T): T {
  return typeof structuredClone === 'function' ? structuredClone(value) : value;
}

/**
 * The attribute / column list as a cache-key part: trimmed, blanks dropped, de-duplicated, sorted; `null` when no
 * attribute is named (a missing list and an empty one are the same request). The same normalisation as
 * `normalizeRequestedAttributes` in XrmDataverseClient.ts, which is not exported (and the shared lib stays unchanged).
 */
function listKey(list: readonly string[] | undefined): string[] | null {
  if (!Array.isArray(list)) return null;
  const cleaned = Array.from(
    new Set(list.filter((n): n is string => typeof n === 'string' && n.trim().length > 0).map(n => n.trim()))
  ).sort();
  return cleaned.length > 0 ? cleaned : null;
}

/** Remove `entry` from `store` only if it is still the entry for `key` (a `clear()` plus a newer request may have replaced it). */
function evict<V>(store: Map<string, Promise<V>>, key: string, entry: Promise<V>): void {
  if (store.get(key) === entry) store.delete(key);
}

export class CachingDataverseClient implements IDataverseClient {
  private readonly records = new Map<string, Promise<unknown>>();
  private readonly metadata = new Map<string, Promise<EntityMetadata>>();

  constructor(private readonly inner: IDataverseClient) {}

  /** Forget every cached entry (sign-out). Requests already in flight still resolve for their own callers. */
  clear(): void {
    this.records.clear();
    this.metadata.clear();
  }

  retrieveSavedQuery(savedQueryId: string): Promise<SavedQueryResult> {
    return this.inner.retrieveSavedQuery(savedQueryId);
  }

  retrieveSavedQueriesForEntity(entityName: string): Promise<SavedQuerySummary[]> {
    return this.inner.retrieveSavedQueriesForEntity(entityName);
  }

  retrieveMultipleRecords<T = Record<string, unknown>>(
    entityName: string,
    fetchXml: string
  ): Promise<FetchMultipleResult<T>> {
    // Row data: never cached.
    return this.inner.retrieveMultipleRecords<T>(entityName, fetchXml);
  }

  retrieveEntityMetadata(entityName: string, attributes?: string[]): Promise<EntityMetadata> {
    const key = JSON.stringify([entityName.toLowerCase(), listKey(attributes)]);
    return this.cached(this.metadata, key, () => this.inner.retrieveEntityMetadata(entityName, attributes));
  }

  retrieveRecord<T = Record<string, unknown>>(entityName: string, id: string, select?: string[]): Promise<T> {
    if (entityName.toLowerCase() !== GRID_CONFIGURATION_ENTITY) {
      return this.inner.retrieveRecord<T>(entityName, id, select);
    }
    const key = JSON.stringify([id.toLowerCase(), listKey(select)]);
    return this.cached(this.records, key, () => this.inner.retrieveRecord<T>(entityName, id, select)) as Promise<T>;
  }

  /** Return the cached Promise for `key` (copying the value for each caller), or start one; evict it if it rejects. */
  private cached<V>(store: Map<string, Promise<V>>, key: string, load: () => Promise<V>): Promise<V> {
    let entry = store.get(key);
    if (!entry) {
      const started = load();
      entry = started;
      store.set(key, started);
      // A failure is never cached.
      started.catch(() => evict(store, key, started));
    }
    const current = entry;
    return current.then(value => {
      try {
        return copyOf(value);
      } catch (err) {
        // A value that cannot be copied would fail every later caller too: drop it so the next call asks again.
        evict(store, key, current);
        throw err;
      }
    });
  }
}
