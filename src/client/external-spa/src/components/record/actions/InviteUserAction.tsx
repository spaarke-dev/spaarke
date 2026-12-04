/**
 * InviteUserAction - "Invite user" in a project record's Contacts section header (R4 D-53, #3469: the retired Project
 * page's Contacts tab was the only place in the SPA that could give a colleague access).
 *
 * OFFERED (hide, don't disable; fail closed) only when THIS project's `/me` entry says `canInvite: true`
 * (`inviteActionLevelOf`, recordAccess.ts; owner C4; #3576). The BFF computes the flag with the grant route's own decision (its
 * Workforce-role ceiling, a contact principal, the level, an active organization), so what is offered is what the route admits,
 * on either plane; the `/me` display level only sets the dialog's ceiling (uac-r2 review of #3630). `false` and unknown (`/me`
 * not read, failed, or the flag absent) offer nothing. The Contacts section shows the caller's issued grants on the list
 * route's own flag (`canListIssuedGrants`).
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
  const level = inviteActionLevelOf(detail.documentsRoot, recordId, callerContext);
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
