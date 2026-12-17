/**
 * A request sequence (ebilling-r1 task 196, review fix): when a page starts a read before an earlier one has answered, only the answer of
 * the latest read may change state. `next()` is called as a read starts and returns its ticket; `isLatest(ticket)` is checked when the
 * response arrives, and a response that is not the latest is dropped.
 */

export interface LatestGuard {
  next(): number;
  isLatest(ticket: number): boolean;
}

export function createLatestGuard(): LatestGuard {
  let current = 0;
  return {
    next: () => ++current,
    isLatest: ticket => ticket === current,
  };
}
