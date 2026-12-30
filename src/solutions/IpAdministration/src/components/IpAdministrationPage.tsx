/**
 * IP Administration (spaarke-ip-module-r1 task 044, FR-27): the page an IP administrator uses to rename, hide or re-suffix a filing type, to
 * set the numbering pattern and scope of IP families, to renumber a family or right, and to see what stays unfinished on IP rights.
 *
 * The gate is the BFF's. On load the page reads `GET /api/ip/admin/numbering` (an admin route): the BFF answers 403 `ip_administrator_required`
 * unless the caller holds the IP Administrator role, and then the page shows only a refusal, with no editable control and no list read. The
 * role is never decided here (ADR-008); this page only reflects the answer. A failure that is not a refusal (sign-in, network, 5xx) is a
 * retryable error, not an editing screen.
 */

import * as React from 'react';
import { Button, MessageBar, MessageBarBody, Spinner, Tab, TabList, Text, makeStyles, tokens } from '@fluentui/react-components';
import type { IpAdminApi, NumberingSetting } from '../services/ipAdminApi';
import type { IpAdminReads } from '../services/ipAdminReads';
import { FilingTypesPanel } from './FilingTypesPanel';
import { NumberingPanel } from './NumberingPanel';
import { RenumberPanel } from './RenumberPanel';
import { UnfinishedPanel } from './UnfinishedPanel';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', height: '100%', overflow: 'auto', backgroundColor: tokens.colorNeutralBackground1 },
  header: { padding: `${tokens.spacingVerticalM} ${tokens.spacingHorizontalL} 0` },
  centered: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM, padding: tokens.spacingHorizontalXXL, alignItems: 'flex-start' },
});

type Gate =
  | { state: 'checking' }
  | { state: 'admitted'; numbering: NumberingSetting }
  | { state: 'refused'; detail: string | null }
  | { state: 'error'; signInFailed: boolean };

type TabName = 'filing-types' | 'numbering' | 'renumber' | 'unfinished';

export interface IpAdministrationPageProps {
  api: IpAdminApi;
  reads: IpAdminReads;
  /** Today's date for the numbering example (tests pass a fixed one). */
  now?: Date;
}

export const IpAdministrationPage: React.FC<IpAdministrationPageProps> = ({ api, reads, now }) => {
  const s = useStyles();
  const [gate, setGate] = React.useState<Gate>({ state: 'checking' });
  const [tab, setTab] = React.useState<TabName>('filing-types');

  const check = React.useCallback(async () => {
    setGate({ state: 'checking' });
    const result = await api.getNumbering();
    if (result.ok) setGate({ state: 'admitted', numbering: result.value });
    else if (result.failure.status === 403) setGate({ state: 'refused', detail: result.failure.detail });
    else setGate({ state: 'error', signInFailed: result.failure.signInFailed });
  }, [api]);

  React.useEffect(() => {
    void check();
  }, [check]);

  if (gate.state === 'checking') {
    return (
      <div className={s.centered} data-testid="ipadmin-checking">
        <Spinner size="small" label="Checking your access…" />
      </div>
    );
  }

  if (gate.state === 'refused') {
    return (
      <div className={s.centered} data-testid="ipadmin-refused">
        <MessageBar intent="error">
          <MessageBarBody>
            <Text weight="semibold">IP administration is for IP administrators.</Text> {gate.detail ?? 'You do not have the IP Administrator role.'} Ask an administrator of
            your environment to give you the role.
          </MessageBarBody>
        </MessageBar>
      </div>
    );
  }

  if (gate.state === 'error') {
    return (
      <div className={s.centered} data-testid="ipadmin-error">
        <MessageBar intent="error">
          <MessageBarBody>
            {gate.signInFailed ? 'Sign-in could not be verified for this session.' : 'IP administration could not be opened.'} Nothing was changed. Retry, or reload the page.
          </MessageBarBody>
        </MessageBar>
        <Button appearance="primary" onClick={() => void check()}>
          Retry
        </Button>
      </div>
    );
  }

  return (
    <div className={s.root} data-testid="ipadmin-page">
      <div className={s.header}>
        <Text as="h1" size={500} weight="semibold">
          IP administration
        </Text>
        <TabList selectedValue={tab} onTabSelect={(_, d) => setTab(d.value as TabName)}>
          <Tab value="filing-types">Filing types</Tab>
          <Tab value="numbering">Numbering</Tab>
          <Tab value="renumber">Renumber</Tab>
          <Tab value="unfinished">Unfinished follow-ups</Tab>
        </TabList>
      </div>
      {tab === 'filing-types' && <FilingTypesPanel api={api} reads={reads} />}
      {tab === 'numbering' && <NumberingPanel api={api} initial={gate.numbering} now={now} />}
      {tab === 'renumber' && <RenumberPanel api={api} reads={reads} />}
      {tab === 'unfinished' && <UnfinishedPanel api={api} />}
    </div>
  );
};
