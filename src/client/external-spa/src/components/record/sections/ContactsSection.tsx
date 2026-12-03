/**
 * Contacts - a project's people (R4 D-53, #3469: the retired Project page's Contacts tab, now a section of the record view).
 *
 * `ContactsOrganizations` (the project's contacts and organisations, read-only) for every caller who may open the record.
 * `IssuedGrantsList` (the access the CALLER granted on this project, with Revoke) only when the caller may invite
 * (`inviteLevelOf`: Collaborate or Full Access on THIS project, known from `/me`, and not on the workforce plane; owner C4).
 * While `/me` is unknown or failed, for View Only and for a project `/me` has no level for, the grants are not read at all
 * (fail closed, hide don't disable). The intro line follows the "Invite user" rule (`inviteActionLevelOf`).
 * "Invite user" is the section header's action, owned by the `invite` action host (`actions/InviteUserAction.tsx`), which
 * asks this section to re-read (`refreshSection('contacts')`) after a grant so the new grant is listed.
 *
 * Refresh (or a grant) remounts the block, which re-reads both lists. A section for any other record renders nothing (no
 * config lists one; this keeps a wrong config inert).
 */
import * as React from 'react';
import { Text, makeStyles, tokens } from '@fluentui/react-components';
import { ContactsOrganizations } from '../../ContactsOrganizations';
import { IssuedGrantsList } from '../../IssuedGrantsList';
import { activePlaneOrNull } from '../../../auth/backend-selection';
import { inviteActionLevelOf, inviteLevelOf } from '../recordAccess';
import type { RecordSectionContext } from '../recordTemplate.types';
import { RecordSectionCard } from './RecordSectionCard';

const useStyles = makeStyles({
  intro: {
    display: 'block',
    marginBottom: tokens.spacingVerticalM,
    color: tokens.colorNeutralForeground2,
  },
});

/** The retired Contacts tab's line, shown only to a caller who may invite. */
export const CONTACTS_INVITE_INTRO = 'Give colleagues from your organization access to this project.';

export const ContactsSection: React.FC<RecordSectionContext> = ({
  detail,
  recordId,
  callerContext,
  refreshSignal,
  headerActions,
}) => {
  const styles = useStyles();
  if (detail.entity !== 'sprk_project') return null;
  const plane = activePlaneOrNull();
  const mayList = inviteLevelOf(detail.documentsRoot, recordId, callerContext, plane) !== undefined;
  const mayInvite = inviteActionLevelOf(detail.documentsRoot, recordId, callerContext, plane) !== undefined;
  return (
    <RecordSectionCard id="contacts" actions={headerActions}>
      <div data-testid="record-detail-contacts" key={refreshSignal}>
        {mayInvite && (
          <Text size={200} className={styles.intro} data-testid="record-contacts-invite-intro">
            {CONTACTS_INVITE_INTRO}
          </Text>
        )}
        {mayList && <IssuedGrantsList recordType="project" recordId={recordId} />}
        <ContactsOrganizations projectId={recordId} />
      </div>
    </RecordSectionCard>
  );
};
