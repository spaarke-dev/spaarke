/**
 * Contacts - a project's people (R4 D-53, #3469: the retired Project page's Contacts tab, now a section of the record view).
 *
 * `ContactsOrganizations` (the project's contacts and organisations, read-only) for every caller who may open the record.
 * `IssuedGrantsList` (the access the CALLER granted on this project, with Revoke) only when THIS project's `/me` entry says
 * `canListIssuedGrants: true` with a Collaborate or Full Access level (`inviteLevelOf`; owner C4; #3576: the BFF's answer of
 * the list route's own decision). While `/me` is unknown or failed, when the flag is `false` or absent, and for a project `/me`
 * has no level for, the grants are not read at all (fail closed, hide don't disable). Each row's Revoke is shown only when the
 * entry also says `canRevokeIssuedGrants: true` (`mayRevokeIssuedGrants`: the revoke route's own ceiling, Write on the grant
 * row, and record decision), so a caller who may list but not revoke sees the list without Revoke. The intro line follows the "Invite user"
 * rule (`inviteActionLevelOf`, `canInvite`).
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
import { inviteActionLevelOf, inviteLevelOf, mayRevokeIssuedGrants } from '../recordAccess';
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
  const mayList = inviteLevelOf(detail.documentsRoot, recordId, callerContext) !== undefined;
  const mayInvite = inviteActionLevelOf(detail.documentsRoot, recordId, callerContext) !== undefined;
  return (
    <RecordSectionCard id="contacts" actions={headerActions}>
      <div data-testid="record-detail-contacts" key={refreshSignal}>
        {mayInvite && (
          <Text size={200} className={styles.intro} data-testid="record-contacts-invite-intro">
            {CONTACTS_INVITE_INTRO}
          </Text>
        )}
        {mayList && (
          <IssuedGrantsList
            recordType="project"
            recordId={recordId}
            canRevoke={mayRevokeIssuedGrants(detail.documentsRoot, recordId, callerContext)}
          />
        )}
        <ContactsOrganizations projectId={recordId} />
      </div>
    </RecordSectionCard>
  );
};
