/**
 * useCandidateDisplayValues — resolves the association panel's candidate display values through the reader's own
 * access (the host's `writeContext.webApi`), batched per table by `resolveCandidateDisplayValuesDetailed`.
 *
 * Candidate names are resolved through the reader's own access; provenance tokens are not a source of display values.
 * Values are cached for the life of the panel, so switching between emails re-reads only candidates not seen yet. A
 * candidate with no entry yet is `'pending'` (shown by type, with a spinner) — never a value taken from the provenance.
 *
 * A read that FAILED (network, throttling) is not cached: the candidate shows by type only, and a later render that
 * runs the resolution again (the candidates change, or the bridge changes) reads it once more — at most one retry per
 * id per mount. With no bridge at all the candidates show by type only (not pending), and resolve once one arrives.
 */
import * as React from 'react';
import type { IPolymorphicWebApi } from '@spaarke/ui-components';
import {
  candidateDisplayKey,
  resolveCandidateDisplayValuesDetailed,
  type CandidateDisplayTarget,
  type CandidateDisplayValue,
  type CandidateDisplayValues,
} from '../../logic/connections';

/** Reads of one id per mount: the first, plus one retry after a failure. */
const MAX_READS_PER_ID = 2;

export function useCandidateDisplayValues(
  webApi: IPolymorphicWebApi | undefined,
  targets: readonly CandidateDisplayTarget[]
): CandidateDisplayValues {
  const cacheRef = React.useRef(new Map<string, CandidateDisplayValue | null>());
  // Failed reads per id (not cached as values), and the ids being read right now.
  const failuresRef = React.useRef(new Map<string, number>());
  const inFlightRef = React.useRef(new Set<string>());
  const [version, setVersion] = React.useState(0);
  const mountedRef = React.useRef(true);
  // Set on every mount: StrictMode unmounts and mounts again, and a read started before that must still update.
  React.useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  // One stable string per distinct set of targets, so a re-derived (but equal) list does not re-run the effect.
  const targetsKey = React.useMemo(
    () =>
      Array.from(new Set(targets.map(t => candidateDisplayKey(t.entity, t.id))))
        .sort()
        .join('|'),
    [targets]
  );
  const targetsRef = React.useRef(targets);
  targetsRef.current = targets;

  // Runs again when the bridge arrives or changes. A host that rebuilds its bridge object each render re-runs this
  // effect each render; that reads nothing new: cached, in-flight and exhausted ids are skipped.
  React.useEffect(() => {
    if (!webApi) return;
    const missing = targetsRef.current.filter(t => {
      const key = candidateDisplayKey(t.entity, t.id);
      return (
        !cacheRef.current.has(key) &&
        !inFlightRef.current.has(key) &&
        (failuresRef.current.get(key) ?? 0) < MAX_READS_PER_ID
      );
    });
    if (missing.length === 0) return;
    const keys = missing.map(t => candidateDisplayKey(t.entity, t.id));
    keys.forEach(key => inFlightRef.current.add(key));
    void resolveCandidateDisplayValuesDetailed(webApi, missing).then(({ values, failed }) => {
      keys.forEach(key => inFlightRef.current.delete(key));
      values.forEach((value, key) => {
        if (failed.has(key)) {
          failuresRef.current.set(key, (failuresRef.current.get(key) ?? 0) + 1);
        } else {
          cacheRef.current.set(key, value);
        }
      });
      if (mountedRef.current) setVersion(v => v + 1);
    });
  }, [targetsKey, webApi]);

  // A snapshot per resolution, so consumers memoise on it. A failed id, and every id while there is no bridge, is
  // unreadable (shown by type only) rather than pending.
  const hasWebApi = !!webApi;
  return React.useMemo(() => {
    const snapshot = new Map(cacheRef.current);
    failuresRef.current.forEach((_count, key) => {
      if (!snapshot.has(key)) snapshot.set(key, null);
    });
    if (!hasWebApi) {
      for (const t of targetsRef.current) {
        const key = candidateDisplayKey(t.entity, t.id);
        if (!snapshot.has(key)) snapshot.set(key, null);
      }
    }
    return snapshot;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [version, hasWebApi, targetsKey]);
}
