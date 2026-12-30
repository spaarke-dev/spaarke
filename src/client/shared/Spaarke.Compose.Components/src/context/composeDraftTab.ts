/**
 * composeDraftTab — which tab an editor is in, so that a blank tab gets back only the unsaved text that was written in it.
 *
 * A host with tabs provides the id of the tab around its content:
 *   - an id that no other tab has or will have, in any session: the draft belongs to that tab;
 *   - {@link NO_DRAFT_TAB}, when it has no such id: the tab does not get a draft back.
 * A host without tabs provides nothing (null): the draft belongs to the browser tab the page is open in.
 */

import * as React from 'react';

/** A tab that cannot be told apart from other tabs. */
export const NO_DRAFT_TAB = '';

export const ComposeDraftTabContext = React.createContext<string | null>(null);
ComposeDraftTabContext.displayName = 'ComposeDraftTabContext';

/**
 * Called by an editor when it starts or stops to hold work that is not saved as a document, and with `true` each time it has
 * written the text of the tab's unsaved draft, so that a host with tabs can keep a tab that has some. `shownDraftId` is the logical
 * id of the unsaved draft that the editor shows, which is one of several when the person opened another text of the tab; there
 * is none for a stored document. `hasMoreText` says whether the tab offers unsaved text that the editor does not show, also when the
 * editor itself holds no unsaved work; without it that is as it was. Null for a host that does not ask.
 */
export const ComposeUnsavedWorkContext = React.createContext<
  ((hasUnsavedWork: boolean, shownDraftId?: string, hasMoreText?: boolean) => void) | null
>(null);
ComposeUnsavedWorkContext.displayName = 'ComposeUnsavedWorkContext';

export function useComposeDraftTab(): string | null {
  return React.useContext(ComposeDraftTabContext);
}
