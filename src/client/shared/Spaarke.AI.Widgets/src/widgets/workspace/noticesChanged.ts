/**
 * noticesChanged - tells whoever shows the person's rules notices that the list has changed, so that it is read again
 * (spaarke-rules-engine-r1 task 609). The host calls `announceNoticesArrived` from its `rules-notice` handler; a live push carries no
 * content (ADR-047), so there is nothing to hand on. A dismissal in one view is announced to the others.
 */

type Listener = () => void;

/** Many notices can arrive together (a sweep): they cause one read. */
export const ARRIVALS_WINDOW_MS = 1000;

const listeners = new Set<Listener>();
let waiting: ReturnType<typeof setTimeout> | null = null;

export function onNoticesChanged(listener: Listener): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

/** `except` is the caller's own listener: it knows already. */
export function announceNoticesChanged(except?: Listener): void {
  Array.from(listeners).forEach(listener => {
    if (listener !== except) listener();
  });
}

export function announceNoticesArrived(): void {
  if (waiting !== null) return;
  waiting = setTimeout(() => {
    waiting = null;
    announceNoticesChanged();
  }, ARRIVALS_WINDOW_MS);
}
