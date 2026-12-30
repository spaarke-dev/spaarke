/**
 * Rule Review page shell (ebilling-r1 task 077, FR-28): the rule set list and the review of one rule set. Rule sets are not created
 * here (116): a rule set comes with its Procedure.
 *
 * No router (ADR-026): the open rule set is state. Access is decided by the server (D-76, admin-only): the page does not guess.
 * ISS-076: a successful list grants nothing; the write controls of the open rule set are its read's flags (`permissions`, one per write
 * route family), and the read-only banner shows when those flags are all false. The billing-admin 403 (reasonCode
 * `sdap.access.deny.insufficient_privilege`) still turns the page read-only (every write control hidden, a notice shown) as a backstop; a
 * list that is itself refused that way shows the notice alone. Any other 403 (a Procedure's `insufficient_rights`, a
 * `system_failure`) refuses that one call: it shows its own notice and leaves the access as it was. A 503 `ebilling.disabled` shows the feature-disabled notice.
 */

import * as React from 'react';
import { Button, Spinner, makeStyles, tokens } from '@fluentui/react-components';
import { NoticeBar, PageNotice, failureNotice, type Notice } from './components/Notices';
import { RuleSetDetailView } from './components/RuleSetDetailView';
import { RuleSetListView } from './components/RuleSetListView';
import { useFirmNames } from './components/useFirmNames';
import type { FirmLookup } from './services/firmLookup';
import type { ProcedureLinkMap, ProcedureLinks } from './services/procedureLinks';
import {
  accessAfterFailure,
  accessAfterList,
  isBillingAdminRefusal,
  isEbillingDisabled,
  readOnlyBanner,
  type ApiFailure,
  type PageAccess,
  type RuleSetApi,
  type RuleSetPermissions,
  type RuleSetSummary,
} from './services/ruleSetApi';

const useStyles = makeStyles({
  root: {
    display: 'flex', flexDirection: 'column', height: '100%', overflow: 'hidden',
    backgroundColor: tokens.colorNeutralBackground1, color: tokens.colorNeutralForeground1,
  },
  banner: { padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalL} 0` },
  fill: { flexGrow: 1, minHeight: 0 },
  centered: { display: 'flex', alignItems: 'center', justifyContent: 'center', height: '100%' },
  retry: { marginTop: tokens.spacingVerticalM },
});

export interface AppProps {
  api: RuleSetApi;
  firmLookup: FirmLookup;
  procedureLinks: ProcedureLinks;
  /** DEF-069: a rule set to open at launch (`services/launch.ts`); absent, the page opens on the list. Back still reaches the list. */
  initialRuleSetId?: string;
}

export const App: React.FC<AppProps> = ({ api, firmLookup, procedureLinks, initialRuleSetId }) => {
  const s = useStyles();
  const [access, setAccess] = React.useState<PageAccess>('unknown');
  const [disabled, setDisabled] = React.useState(false);
  const [listRefused, setListRefused] = React.useState(false);
  const [ruleSets, setRuleSets] = React.useState<RuleSetSummary[] | null>(null);
  const [procedures, setProcedures] = React.useState<ProcedureLinkMap>('unknown');
  const [listNotice, setListNotice] = React.useState<Notice | null>(null);
  const [openId, setOpenId] = React.useState<string | null>(initialRuleSetId ?? null);
  // The open rule set's write flags as its view last read them; null while not known (none open, loading, a failed read).
  const [openPermissions, setOpenPermissions] = React.useState<RuleSetPermissions | null>(null);
  const firmNames = useFirmNames(firmLookup, [
    ...(ruleSets ?? []).map(r => r.firmId),
    ...(procedures === 'unknown' ? [] : Object.values(procedures).map(p => p?.firmId ?? null)),
  ]);

  /** Every failure of every call comes through here: the billing-admin 403 is read-only, a disabled flag is its own notice. */
  const onFailure = React.useCallback((failure: ApiFailure): void => {
    if (isEbillingDisabled(failure)) setDisabled(true);
    else setAccess(prev => accessAfterFailure(prev, failure));
  }, []);

  const loadList = React.useCallback(async (): Promise<void> => {
    const [result, links] = await Promise.all([api.list(), procedureLinks.all()]);
    if (result.ok) {
      setProcedures(links);
      setRuleSets(result.value);
      setListNotice(null);
      setListRefused(false);
      setAccess(prev => accessAfterList(prev));
      return;
    }

    onFailure(result.failure);
    setRuleSets([]);
    if (isBillingAdminRefusal(result.failure)) setListRefused(true);
    else setListNotice(failureNotice(result.failure, 'The rule sets could not be loaded'));
  }, [api, procedureLinks, onFailure]);

  React.useEffect(() => {
    void loadList();
  }, [loadList]);

  const banner = readOnlyBanner(access, openId ? openPermissions : null);

  if (disabled) {
    return (
      <PageNotice testId="ebilling-disabled" title="eBilling is not enabled">
        The eBilling feature is switched off for this environment, so rule sets cannot be reviewed here. Ask an administrator to enable it.
      </PageNotice>
    );
  }

  if (ruleSets === null && access === 'unknown') {
    return (
      <div className={s.centered} data-testid="page-loading">
        <Spinner size="large" label="Loading rule sets" />
      </div>
    );
  }

  if (listRefused) {
    return (
      <PageNotice testId="read-only-notice" title="Read only">
        You do not have the billing administrator right, so you cannot see or change rule sets. Ask an administrator to grant it.
        <br />
        <Button appearance="primary" className={s.retry} onClick={() => void loadList()}>
          Check again
        </Button>
      </PageNotice>
    );
  }

  return (
    <div className={s.root}>
      {banner && (
        <div className={s.banner} data-testid="read-only-banner">
          <NoticeBar
            notice={{
              intent: 'warning',
              title: banner === 'notAdmin' ? 'Read only' : 'Permissions could not be checked',
              text:
                banner === 'notAdmin'
                  ? 'You do not have the billing administrator right, so changes are not available. You can still look at the rules.'
                  : 'Your permissions for this rule set could not be checked. Reload to try again.',
            }}
          />
        </div>
      )}

      <div className={s.fill}>
        {openId ? (
          <RuleSetDetailView
            key={openId}
            api={api}
            firmLookup={firmLookup}
            procedureLinks={procedureLinks}
            ruleSetId={openId}
            access={access}
            onPermissions={setOpenPermissions}
            onBack={() => {
              setOpenPermissions(null);
              setOpenId(null);
              void loadList();
            }}
            onFailure={onFailure}
            onListChanged={() => void loadList()}
          />
        ) : (
          <>
            {listNotice && (
              <div className={s.banner}>
                <NoticeBar notice={listNotice} onDismiss={() => setListNotice(null)} />
              </div>
            )}
            <RuleSetListView
              ruleSets={ruleSets}
              procedures={procedures}
              firmNames={firmNames}
              onOpen={setOpenId}
              onRefresh={() => void loadList()}
            />
          </>
        )}
      </div>
    </div>
  );
};
