/**
 * DocketReviewQueueWidgetDrafts - the corrections the person has typed on review cards and has neither saved nor dropped
 * (spaarke-rules-engine-r1, issue #4873). They are held for the life of the page, outside the widget: the Console takes a workspace tab
 * off the page when another one is opened, and what was typed must be there on the way back.
 */
import type { CorrectionDraft } from './DocketReviewQueueWidgetModel';

/** `sent`: its save was sent, and no card has said since how it ended. */
const kept = new Map<string, { draft: CorrectionDraft; sent: boolean }>();

/** The one kept last is the one to return to. */
export function keepDraft(candidateId: string, draft: CorrectionDraft): void {
  kept.delete(candidateId);
  kept.set(candidateId, { draft, sent: false });
}

export function markDraftSent(candidateId: string): void {
  const one = kept.get(candidateId);
  if (one) one.sent = true;
}

export const forgetDraft = (candidateId: string): boolean => kept.delete(candidateId);

export const keptDraft = (candidateId: string): CorrectionDraft | null => kept.get(candidateId)?.draft ?? null;

export const hasKeptDraft = (): boolean => kept.size > 0;

/**
 * The suggestion to open again: the last one with a typed correction. One whose save was sent is not opened by itself: it is being
 * saved, or the list says that it was not; its card still holds what was typed.
 */
export function suggestionToResume(): string | null {
  const waiting = Array.from(kept).filter(([, one]) => !one.sent);
  return waiting.length > 0 ? waiting[waiting.length - 1][0] : null;
}

/** For tests: nothing is held. */
export const forgetAllDrafts = (): void => kept.clear();
