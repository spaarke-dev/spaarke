/**
 * DocketReviewQueueWidgetNotSaved - decisions of the docket review queue that were not taken and were answered after their card had
 * gone (spaarke-rules-engine-r1 task 600). They are held for the life of the page, outside the widget, so that the queue says so the
 * next time it is on screen. Each holds ids, a code and the sentence the card would have shown; it goes when the person closes it or
 * opens the suggestion.
 */

import * as React from 'react';
import type { NotSavedDecision } from './DocketReviewCard';

let held: readonly NotSavedDecision[] = [];
const listeners = new Set<() => void>();

function hold(next: readonly NotSavedDecision[]): void {
  held = next;
  listeners.forEach(listener => listener());
}

const others = (candidateId: string) => held.filter(one => one.candidateId !== candidateId);

export const keepNotSaved = (notSaved: NotSavedDecision): void => hold([...others(notSaved.candidateId), notSaved]);

export function forgetNotSaved(candidateId: string): void {
  if (others(candidateId).length < held.length) hold(others(candidateId));
}

/** For tests: nothing is held. */
export const forgetAllNotSaved = (): void => hold([]);

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

export const useNotSaved = (): readonly NotSavedDecision[] => React.useSyncExternalStore(subscribe, () => held);
