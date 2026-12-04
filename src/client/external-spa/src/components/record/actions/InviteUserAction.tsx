/**
 * InviteUserAction - "Invite user" in a project record's Contacts section header (R4 D-53, #3469: the retired Project
 * page's Contacts tab was the only place in the SPA that could give a colleague access).
 *
 * OFFERED (hide, don't disable; fail closed) only when `/me` has answered with a Collaborate or Full Access level for THIS
 * project (`inviteActionLevelOf`, recordAccess.ts; owner C4). While `/me` is unknown or failed, for View Only, for a project
 * `/me` has no level for, on the workforce plane (the grant routes' Workforce-role ceiling refuses it) and for a caller `/me`
 * says belongs to no active organization (403 `no_organization`), nothing is offered. The Contacts section applies the
 * level and plane rules (not the organization one: the list route asks none) to the caller's issued grants.
 * The server re-checks the caller's effective level on every grant (ADR-028 A1); this only decides what is shown.
 *
 * THE DIALOG. `InviteUserDialog`, a `SprkModal` child of the record (Cancel on the left; Esc and the backdrop close neither the
 * dialog nor the record and keep what was typed; the x and Cancel close it; the SprkModal returns focus to the control that
 * opened it, #2707). It lists only the levels at or below the caller's own and shows the server's refusals verbatim. A grant
 * in flight holds the record (`onBusyChange`). After a grant the host asks the Contacts section to re-read
 * (`refreshSection('contacts')`), so the new grant shows in "Access you granted".
 */
import * as React from 'react';
import { InviteUserDialog } from '../../InviteUserDialog';
import { useChildDialog } from '../../createAction';
import { activePlaneOrNull } from '../../../auth/backend-selection';
import { inviteActionLevelOf } from '../recordAccess';
import type { RecordActionHostContext } from '../recordTemplate.types';

export const InviteUserAction: React.FC<RecordActionHostContext> = ({
  detail,
  recordId,
  callerContext,
  onActionChange,
  onBusyChange,
  refreshSection,
}) => {
  const level = inviteActionLevelOf(detail.documentsRoot, recordId, callerContext, activePlaneOrNull());
  const offered = level !== undefined;
  const dialog = useChildDialog();
  // The click reads `show` through a ref, so the offered action stays stable across renders.
  const latest = React.useRef({ show: dialog.show });
  latest.current = { show: dialog.show };

  React.useEffect(() => {
    if (!offered) {
      onActionChange(null);
      return;
    }
    onActionChange({ visible: true, onClick: () => latest.current.show() });
    return () => onActionChange(null);
  }, [offered, onActionChange]);

  const handleGranted = React.useCallback((): void => refreshSection('contacts'), [refreshSection]);

  if (!dialog.open || level === undefined) return null;
  return (
    <InviteUserDialog
      recordType="project"
      projectId={recordId}
      accessLevel={level}
      isOpen
      onClose={dialog.hide}
      onGranted={handleGranted}
      onBusyChange={onBusyChange}
    />
  );
};
