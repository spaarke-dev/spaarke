/**
 * DocketReviewQueueWidgetDrafts - the corrections the person has typed on review cards and has neither saved nor dropped
 * (spaarke-rules-engine-r1, issue #4873). They are held for the life of the page, outside the widget: the Console takes a workspace tab
 * off the page when another one is opened, and what was typed must be there on the way back.
 *
 * One page is one signed-in person. If the Console ever changes account without a page load, this store must start empty, together with
 * the open lists.
 */
import * as React from 'react';
import type { CorrectionDraft } from './DocketReviewQueueWidgetModel';

/** `saving`: its save was sent and has not been answered, whether or not the card that sent it is still on the page. */
const kept = new Map<string, { draft: CorrectionDraft; saving: boolean }>();
const listeners = new Set<() => void>();
const tell = () => listeners.forEach(listener => listener());

const isSaving = (candidateId: string): boolean => kept.get(candidateId)?.saving === true;

/** The one kept last is the one to return to. What is being saved stays as it was sent. */
export function keepDraft(candidateId: string, draft: CorrectionDraft): void {
  if (isSaving(candidateId)) return;
  kept.delete(candidateId);
  kept.set(candidateId, { draft, saving: false });
}

/** What is being saved is not forgotten before the answer: it may be refused. */
export function forgetDraft(candidateId: string): void {
  if (!isSaving(candidateId)) kept.delete(candidateId);
}

export function draftSaveStarted(candidateId: string): void {
  const one = kept.get(candidateId);
  if (one) one.saving = true;
  tell();
}

export function draftSaveEnded(candidateId: string, saved: boolean): void {
  const one = kept.get(candidateId);
  if (saved) kept.delete(candidateId);
  else if (one) one.saving = false;
  tell();
}

export const keptDraft = (candidateId: string): CorrectionDraft | null => kept.get(candidateId)?.draft ?? null;

/** The suggestion to open again: the last one with a typed correction that is not being saved. */
export function suggestionToResume(): string | null {
  const waiting = Array.from(kept).filter(([, one]) => !one.saving);
  return waiting.length > 0 ? waiting[waiting.length - 1][0] : null;
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

export const useDraftSaving = (candidateId: string): boolean =>
  React.useSyncExternalStore(subscribe, () => isSaving(candidateId));

/** For tests: nothing is held. */
export const forgetAllDrafts = (): void => kept.clear();
