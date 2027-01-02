/**
 * Unfinished follow-ups (spaarke-ip-module-r1, PCT filing date): what stays unfinished on IP rights, read fresh from
 * `GET /api/ip/admin/unfinished` when the tab opens and on Refresh. The page changes nothing here.
 *
 * Each of these is said in its own words and never looks like another: loading, nothing unfinished, a kind that could not be read, and a list
 * that is not complete. A right the administrator can't open is never named: one general line says that there are such entries.
 */

import * as React from 'react';
import {
  Button,
  Link,
  MessageBar,
  MessageBarBody,
  Spinner,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { buildRegardingRecordUrl } from '@spaarke/ui-components';
import type { IpAdminApi, UnfinishedEntry, UnfinishedList } from '../services/ipAdminApi';
import type { ApiFailure } from '../../../_ebilling-shared/apiFailure';
import { readFailureText } from './failureText';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM, padding: tokens.spacingHorizontalL, maxWidth: '900px' },
  muted: { color: tokens.colorNeutralForeground3 },
  code: { display: 'block', color: tokens.colorNeutralForeground3, fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200 },
  cell: { verticalAlign: 'top', paddingBlock: tokens.spacingVerticalXS },
});

/** The line for entries about rights the administrator can't open; the same for one and for many. */
export const OTHERS_EXIST = "There are also entries for rights you can't open. Ask somebody with access to secure rights to open this list.";

/** What an entry of a kind says. */
const SAYS: Record<string, string> = {
  CHANGE_OPEN: 'This right was changed, and the follow-up of the change is not finished.',
  CHANGE_NOT_USABLE: "There are recorded changes that can't be used, so their follow-up does not run.",
  OTHER_FILING_DATE: 'This right has another filing date than the PCT application or European patent it comes from.',
  ENGINE_REFUSED: 'The rules engine did not accept the follow-up of this right.',
  MISTAKE_NOT_TRUSTED: "A renewal of this right is reported as closed by mistake, and that report can't be used.",
  SETTLEMENT_NOT_TRUSTED: "A renewal of this right that was closed by mistake has a true outcome, and its records can't be used.",
  ANSWERS_DIFFER: 'The true outcomes recorded for one renewal of this right are not the same.',
  FILING_TYPE_ACTION: 'The filing type of this right was changed, and the Action of the earlier type is still there.',
  PRIORITY_STATEMENT: 'This right says that no priority is claimed, and it has a link that claims priority.',
  NOT_PAID_NOT_CLOSED: 'A renewal of this right is recorded as not paid, and the right is not closed.',
};

/** The codes that change what a kind says. */
const SAYS_BY_CODE: Record<string, string> = {
  'ip_date_copy.setting_off':
    'The filing date of this right was changed. When the follow-up last came to this right, the setting that gives the date to other ' +
    'rights (Ip:PctFilingDateCorrection:Enabled) was off. Once it is on, the follow-up goes on by itself within about a day. ' +
    'This is no fault, and nothing has to be corrected on this right.',
  NO_DATE: 'This right has no filing date, and the PCT application or European patent it comes from has one.',
  'ip_filing_type.action_deleted_earlier': 'The filing type of this right was changed, and the Action of the new type was deleted earlier, so none was added.',
};

/** The parts of the list, for the message about a part that could not be read. */
const PARTS: Record<string, string> = {
  CHANGE_OPEN: 'follow-ups of changes',
  CHANGE_NOT_USABLE: "recorded changes that can't be used",
  OTHER_FILING_DATE: 'filing dates that come from a PCT application or a European patent',
  ENGINE_REFUSED: 'follow-ups the rules engine did not accept',
  MISTAKE_NOT_TRUSTED: 'renewals reported as closed by mistake',
  SETTLEMENT_NOT_TRUSTED: 'true outcomes of such renewals',
  ANSWERS_DIFFER: 'true outcomes that are not the same',
  FILING_TYPE_ACTION: 'Actions of an earlier filing type',
  PRIORITY_STATEMENT: 'statements about priority',
  NOT_PAID_NOT_CLOSED: 'renewals that are not paid, of rights that are not closed',
};

export const saysOf = (entry: UnfinishedEntry): string => (entry.code && SAYS_BY_CODE[entry.code]) || SAYS[entry.kind] || 'Something is not finished.';

const sinceOf = (since: string | null): string => {
  const at = since ? new Date(since) : null;
  return at && !Number.isNaN(at.getTime()) ? at.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' }) : '';
};

type Read = { state: 'loading' } | { state: 'failed'; failure: ApiFailure } | { state: 'read'; list: UnfinishedList };

export interface UnfinishedPanelProps {
  api: IpAdminApi;
}

export const UnfinishedPanel: React.FC<UnfinishedPanelProps> = ({ api }) => {
  const s = useStyles();
  const [read, setRead] = React.useState<Read>({ state: 'loading' });
  const [readCount, setReadCount] = React.useState(0);

  React.useEffect(() => {
    let live = true;
    setRead({ state: 'loading' });
    void api.getUnfinished().then(result => {
      if (live) setRead(result.ok ? { state: 'read', list: result.value } : { state: 'failed', failure: result.failure });
    });
    return () => {
      live = false;
    };
  }, [api, readCount]);

  const list = read.state === 'read' ? read.list : null;
  // Only a list that was read completely, and hides nothing, is "nothing".
  const nothing = list !== null && list.entries.length === 0 && !list.othersExist && list.notRead.length === 0 && !list.notComplete;

  return (
    <div className={s.root} data-testid="unfinished-panel">
      <Text className={s.muted}>What stays unfinished on IP rights and needs somebody to look at it. Nothing is changed here: open the right to correct it.</Text>
      <div>
        <Button onClick={() => setReadCount(n => n + 1)} disabled={read.state === 'loading'} data-testid="unfinished-refresh">
          Refresh
        </Button>
      </div>
      {read.state === 'loading' && <Spinner size="tiny" label="Loading the unfinished follow-ups…" />}
      {read.state === 'failed' && (
        <MessageBar intent="error" data-testid="unfinished-failed">
          <MessageBarBody>{readFailureText(read.failure, 'read the unfinished follow-ups')}</MessageBarBody>
        </MessageBar>
      )}
      {list && list.notRead.length > 0 && (
        <MessageBar intent="error" layout="multiline" data-testid="unfinished-not-read">
          <MessageBarBody>
            These parts could not be read completely, so entries can be missing: {list.notRead.map(kind => PARTS[kind] ?? kind).join('; ')}. Refresh the list. If they
            still can&apos;t be read, ask your system administrator.
          </MessageBarBody>
        </MessageBar>
      )}
      {list?.notComplete && (
        <MessageBar intent="warning" data-testid="unfinished-not-complete">
          <MessageBarBody>This list is not complete. There are more entries than it can go through.</MessageBarBody>
        </MessageBar>
      )}
      {nothing && <Text data-testid="unfinished-nothing">Nothing is unfinished.</Text>}
      {list && list.entries.length > 0 && (
        <Table aria-label="Unfinished follow-ups" size="small" data-testid="unfinished-list">
          <TableHeader>
            <TableRow>
              <TableHeaderCell>IP right</TableHeaderCell>
              <TableHeaderCell>What is unfinished</TableHeaderCell>
              <TableHeaderCell>Since</TableHeaderCell>
            </TableRow>
          </TableHeader>
          <TableBody>
            {list.entries.map(entry => (
              <TableRow key={`${entry.kind}|${entry.right?.id ?? ''}|${entry.code ?? ''}`}>
                <TableCell className={s.cell}>
                  {entry.right && (
                    <Link href={buildRegardingRecordUrl('sprk_ipright', entry.right.id) ?? undefined} target="_blank" rel="noopener noreferrer">
                      {entry.right.name ?? 'IP right without a name'}
                    </Link>
                  )}
                </TableCell>
                <TableCell className={s.cell}>
                  {saysOf(entry)}
                  {entry.code && <span className={s.code}>{entry.code}</span>}
                </TableCell>
                <TableCell className={s.cell}>{sinceOf(entry.since)}</TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}
      {list?.othersExist && <Text data-testid="unfinished-others">{OTHERS_EXIST}</Text>}
    </div>
  );
};
