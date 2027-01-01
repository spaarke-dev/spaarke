/**
 * DocketReviewCardPreview - what the decision on a review card would bring, and the Tasks the person leaves out of it
 * (spaarke-rules-engine-r1 task 408b-2). `useTaskPreview` holds the rules; here the card says what it asks for.
 *
 * Rules held here:
 * - The preview is read when the card offers a decision, again when the event type or the date changes, and again for another version of
 *   the card.
 * - The choices and their reasons are gone with the card, and are never kept as a draft.
 */
import * as React from 'react';
import { useTaskPreview, type TaskPreviewState } from '@spaarke/ui-components';
import type { PreviewAsk, ReviewFailure } from './DocketReviewQueueWidgetModel';
import type { ReviewQueueService } from './DocketReviewQueueWidgetService';

export type CardPreview = TaskPreviewState<ReviewFailure>;

export function useCardPreview(
  service: ReviewQueueService,
  candidateId: string,
  asked: PreviewAsk | null
): CardPreview {
  const read = React.useCallback((ask: PreviewAsk) => service.preview(candidateId, ask), [service, candidateId]);
  return useTaskPreview(read, asked && { ...asked, subject: asked.version });
}
