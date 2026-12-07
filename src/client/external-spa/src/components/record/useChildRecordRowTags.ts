/**
 * useChildRecordRowTags — marks the name links of a shared-grid list with the row key `refocusChildRecordRow` looks for
 * (spaarke-SPA-external-access-platform-r4 D-25, #2960).
 *
 * WHY. A record-template section that re-reads when its child record closes (the Invoices section) must get focus back on
 * the row that opened the child (`childRecord.ts`: the close asks the section to re-read, which draws its rows anew, then
 * `refocusChildRecordRow` waits for the control marked `data-child-record="{entity}:{id}"`). The hand-rolled list put that
 * attribute on each row button itself. The shared grid draws the name link, and its cells take no host attributes, so this
 * hook marks the links after the grid has drawn them, and again whenever it draws them anew (a re-read, a sort, a resize).
 *
 * HOW. A link is matched to its row by the text it shows (`labelOf(row)`, the value of the grid's first column). Rows that
 * show the same text are given their ids in the order the host loaded them, to the links in the order the grid draws them:
 * exact until the user sorts a column on which two rows tie, then the focus may return to the twin (a sort never changes
 * which invoice was opened, only which of two identically named rows gets focus). Only body links are marked (a grid cell's
 * button; the header's sort and menu buttons are not).
 *
 * It lives in its own file, not in the host that mounts the grid: the grid-mounting guard
 * (ExternalSpaGridViewSelectorGuardTests) restricts what such a file may contain, and this is plain DOM reading.
 */
import * as React from 'react';
import { CHILD_RECORD_ATTRIBUTE, childRecordKeyOf } from './childRecord';

export function useChildRecordRowTags(
  containerRef: React.RefObject<HTMLElement | null>,
  entity: string,
  rows: ReadonlyArray<Record<string, unknown>>,
  idAttribute: string,
  labelOf: (row: Record<string, unknown>) => string
): void {
  // `labelOf` is a host function that may change identity every render; the latest is read when the DOM changes.
  const labelRef = React.useRef(labelOf);
  labelRef.current = labelOf;

  React.useEffect(() => {
    const container = containerRef.current;
    if (!container) return undefined;

    const idsByLabel = new Map<string, string[]>();
    for (const row of rows) {
      const id = row[idAttribute];
      if (typeof id !== 'string' || id === '') continue;
      const label = labelRef.current(row).trim();
      // A row with no name has no link text to match; a blank label would also match an icon-only button (a row action).
      if (!label) continue;
      const ids = idsByLabel.get(label);
      if (ids) ids.push(id);
      else idsByLabel.set(label, [id]);
    }

    const tag = (): void => {
      const drawn = new Map<string, number>();
      container.querySelectorAll<HTMLElement>('[role="gridcell"] button').forEach(button => {
        const label = (button.textContent ?? '').trim();
        if (!label) return; // an icon-only button (a row action such as Delete) is never a name link
        const ids = idsByLabel.get(label);
        if (!ids) return;
        const index = drawn.get(label) ?? 0;
        drawn.set(label, index + 1);
        const key = childRecordKeyOf(entity, ids[Math.min(index, ids.length - 1)]);
        if (button.getAttribute(CHILD_RECORD_ATTRIBUTE) !== key) button.setAttribute(CHILD_RECORD_ATTRIBUTE, key);
      });
    };

    tag();
    // Only added and removed nodes: marking a link changes an attribute, which this observer does not watch (no loop).
    const observer = new MutationObserver(tag);
    observer.observe(container, { childList: true, subtree: true });
    return () => observer.disconnect();
  }, [containerRef, entity, rows, idAttribute]);
}
