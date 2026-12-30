/**
 * searchHitOpener — how a Search Results hit's title opens its document in the Console (#4237).
 *
 * Owner decision 2026-12-13: a hit opens the document's RECORD FORM in the canonical modal-decision Layout 1 modal
 * (`Xrm.Navigation.navigateTo` entityrecord, target 2, position 1, 85% x 85%). That shape lives in ONE place,
 * `createXrmNavigationService().openRecordModal` (`@spaarke/ui-components`, sized from `OOB_MODAL_SIZES.record`); this
 * file only supplies the table name and the "is there an Xrm to open it in" gate.
 *
 * @see docs/standards/MODAL-DECISION-CRITERIA.md
 * @see .claude/patterns/ui/record-modal-selection.md
 * @see docs/architecture/ASSISTANT-SURFACE-LAUNCH-MECHANISM.md §2.1
 */

import { createXrmNavigationService, getXrm } from '@spaarke/ui-components';

/** The Dataverse table a search hit's `documentId` identifies. */
export const SEARCH_HIT_ENTITY = 'sprk_document';

/**
 * The open-document callback for the Search Results widget's data, or undefined when no frame can navigate (then the
 * widget shows plain titles, never a dead link). A failed open logs a fixed message only: no ids, names or excerpts
 * (ADR-015).
 */
export function createSearchHitOpener(): ((documentId: string) => void) | undefined {
  if (!getXrm('navigation')?.Navigation) return undefined;
  const navigation = createXrmNavigationService();
  if (!navigation.openRecordModal) return undefined;
  return (documentId: string): void => {
    void navigation.openRecordModal?.(SEARCH_HIT_ENTITY, documentId).catch(() => {
      console.warn('[SearchResults] could not open the document record');
    });
  };
}

/** `widgetData` with `openDocument` added when the host can open a record; otherwise `widgetData` unchanged. */
export function withSearchHitOpener(widgetData: unknown): unknown {
  const openDocument = createSearchHitOpener();
  if (!openDocument || widgetData === null || typeof widgetData !== 'object') return widgetData;
  return { ...(widgetData as Record<string, unknown>), openDocument };
}
