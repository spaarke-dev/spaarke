/**
 * useCandidateDisplayValues — resolves the association panel's candidate display values through the reader's own
 * access (the host's `writeContext.webApi`), batched per table by `resolveCandidateDisplayValues`.
 *
 * Candidate names are resolved through the reader's own access; provenance tokens are not a source of display values.
 * Values are cached for the life of the panel, so switching between emails re-reads only candidates not seen yet. A
 * candidate with no entry yet is `'pending'` (shown by type, with a spinner) — never a value taken from the provenance.
 */
import * as React from 'react';
import type { IPolymorphicWebApi } from '@spaarke/ui-components';
import {
  candidateDisplayKey,
  resolveCandidateDisplayValues,
  type CandidateDisplayTarget,
  type CandidateDisplayValue,
  type CandidateDisplayValues,
} from '../../logic/connections';

export function useCandidateDisplayValues(
  webApi: IPolymorphicWebApi | undefined,
  targets: readonly CandidateDisplayTarget[]
): CandidateDisplayValues {
  const cacheRef = React.useRef(new Map<string, CandidateDisplayValue | null>());
  const [version, setVersion] = React.useState(0);
  // The latest bridge, read when a resolution starts: a host that rebuilds its bridge object each render must not
  // restart the resolution (or empty the cache) every render.
  const webApiRef = React.useRef(webApi);
  webApiRef.current = webApi;
  const mountedRef = React.useRef(true);
  React.useEffect(
    () => () => {
      mountedRef.current = false;
    },
    []
  );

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

  React.useEffect(() => {
    const api = webApiRef.current;
    if (!api) return;
    const missing = targetsRef.current.filter(t => !cacheRef.current.has(candidateDisplayKey(t.entity, t.id)));
    if (missing.length === 0) return;
    void resolveCandidateDisplayValues(api, missing).then(resolved => {
      resolved.forEach((value, key) => cacheRef.current.set(key, value));
      if (mountedRef.current) setVersion(v => v + 1);
    });
  }, [targetsKey]);

  // A snapshot per resolution, so consumers memoise on it.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  return React.useMemo(() => new Map(cacheRef.current), [version]);
}
