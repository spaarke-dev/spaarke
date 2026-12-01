/**
 * Contacts - a project's people (R4 D-53, #3469: the retired Project page's Contacts tab, now a section of the record view).
 *
 * `ContactsOrganizations` (the project's contacts and organisations, read-only) for every caller who may open the record.
 * `IssuedGrantsList` (the access the CALLER granted on this project, with Revoke) only when the caller may invite
 * (`inviteLevelOf`: Collaborate or Full Access on THIS project, known from `/me`; owner C4). While `/me` is unknown or failed,
 * for View Only and for a project `/me` has no level for, the grants are not read at all (fail closed, hide don't disable).
 * "Invite user" is the section header's action, owned by the `invite` action host (`actions/InviteUserAction.tsx`), which
 * asks this section to re-read (`refreshSection('contacts')`) after a grant so the new grant is listed.
 *
 * Refresh (or a grant) remounts the block, which re-reads both lists. A section for any other record renders nothing (no
 * config lists one; this keeps a wrong config inert).
 */
import * as React from 'react';
import { ContactsOrganizations } from '../../ContactsOrganizations';
import { IssuedGrantsList } from '../../IssuedGrantsList';
import { inviteLevelOf } from '../recordAccess';
import type { RecordSectionContext } from '../recordTemplate.types';
import { RecordSectionCard } from './RecordSectionCard';

export const ContactsSection: React.FC<RecordSectionContext> = ({
  detail,
  recordId,
  callerContext,
  refreshSignal,
  headerActions,
}) => {
  if (detail.entity !== 'sprk_project') return null;
  const mayInvite = inviteLevelOf(detail.documentsRoot, recordId, callerContext) !== undefined;
  return (
    <RecordSectionCard id="contacts" actions={headerActions}>
      <div data-testid="record-detail-contacts" key={refreshSignal}>
        {mayInvite && <IssuedGrantsList recordType="project" recordId={recordId} />}
        <ContactsOrganizations projectId={recordId} />
      </div>
    </RecordSectionCard>
  );
};
