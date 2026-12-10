/**
 * Record-template wiring shared by the lists and the message thread that own a create dialog
 * (spaarke-SPA-external-access-platform-r4 task 004, FR-03).
 *
 * Inside the record template the create entry point is a header action (Upload, New message, Add event: in the header of
 * the list's own section since task 009), not the list's own button. A list opts in by receiving a `CreateActionReporter`
 * from its section: it then renders no create button, tells the template when its create action is available
 * (`useOfferCreateAction`, hide don't disable) and keeps rendering its own dialog, which is therefore a React descendant
 * of the parent record modal. Outside the template (the project page and the other hosts) no reporter is passed and the
 * list's own button works as before.
 *
 * The availability rule stays where it was: each list passes the same boolean its own button used.
 */
import * as React from 'react';

/** A create action a list offers to the template (its section header). Structurally the template's `RecordHostAction`. */
export interface CreateActionOffer {
  visible: boolean;
  onClick: () => void;
  /**
   * Task 006 (FR-06 / FR-07): the right behind the action as the list knows it from the BFF's answers (`createRightOf`):
   * `true` / `false`, or `null` while unknown (loading, failed, not said). The template's "Your access" and the sections'
   * read-only lines are derived from it; the section header shows the action only when it is `true`.
   */
  right?: boolean | null;
}

/** What a list calls to offer (or, with `null`, withdraw) its create action. */
export type CreateActionReporter = (action: CreateActionOffer | null) => void;

/**
 * Offers `open` to the template while `visible`, withdraws it when it goes and when the list unmounts. `open` is read
 * through a ref, so a new closure never re-reports the action; the report changes only when `visible` or `right` change.
 */
export function useOfferCreateAction(
  report: CreateActionReporter | undefined,
  visible: boolean,
  open: () => void,
  right?: boolean | null
): void {
  const openRef = React.useRef(open);
  openRef.current = open;
  const reportRef = React.useRef(report);
  reportRef.current = report;
  const reporting = report !== undefined;
  React.useEffect(() => {
    if (!reporting) return;
    reportRef.current?.({ visible, onClick: () => openRef.current(), right });
  }, [reporting, visible, right]);
  React.useEffect(
    () => () => {
      reportRef.current?.(null);
    },
    []
  );
}

/**
 * The open state of one child dialog, with stable `show` / `hide`. Focus is not handled here: the dialog is a SprkModal,
 * which returns focus to the control that opened it when it closes, to the record dialog that control sat in when it is
 * gone, and to the menu button when it was an item of a portalled menu (#2707; this hook used to do it, task 004).
 */
export function useChildDialog(): { open: boolean; show: () => void; hide: () => void } {
  const [open, setOpen] = React.useState(false);
  const show = React.useCallback(() => setOpen(true), []);
  const hide = React.useCallback(() => setOpen(false), []);
  return { open, show, hide };
}
