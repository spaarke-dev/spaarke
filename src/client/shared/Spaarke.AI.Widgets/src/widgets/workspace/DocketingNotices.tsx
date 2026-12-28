/**
 * DocketingNotices - the Notices view of the Docketing screen (spaarke-rules-engine-r1 task 609): the person's rules notices, each with
 * its words, the record it names, a way to that record, and Dismiss. Opening or dismissing a notice changes nothing on the record.
 *
 * A list that could not be read is said, and is not shown as an empty one. A record that cannot be read is neither named nor linked.
 *
 * A long list shows more as its end comes into view (ADR-051: no pager). ADR-021: Fluent v9 and tokens only.
 */
import * as React from 'react';
import {
  Button,
  MessageBar,
  MessageBarBody,
  Spinner,
  Text,
  Title3,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { thinScrollbarStyle } from '@spaarke/ui-components';
import {
  RECORD_NOT_READ_TEXT,
  dueText,
  readNoticeRecord,
  recordNoun,
  type DocketingNotice,
  type NoticeRecord,
  type NoticeRecordSource,
} from './DocketingNoticesModel';
import { announceNoticesChanged } from './noticesChanged';
import {
  NoticeFrame,
  NoticeItems,
  useNoticeFocus,
  type NoticeRowProps,
  type PendingNoticesState,
} from './pendingNotices';

export const OPEN_LABEL = 'Open';
export const NO_NOTICES_TEXT = 'You have no notices.';
export const NOTICES_FAILED_TEXT = 'Your notices could not be read.';
export const NOTICE_RECORD_NOT_OPENED_TEXT = 'The record could not be opened.';

/** Each shown notice reads its record, so a long list is shown in parts. */
export const NOTICES_STEP = 25;

export interface DocketingNoticesHost {
  records: NoticeRecordSource | undefined;
  openRecord?: (table: string, id: string) => Promise<unknown> | undefined;
}

const useStyles = makeStyles({
  root: {
    height: '100%',
    minWidth: 0,
    minHeight: 0,
    boxSizing: 'border-box',
    overflowY: 'auto',
    overflowX: 'hidden',
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
    paddingTop: tokens.spacingVerticalM,
    paddingBottom: tokens.spacingVerticalM,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
    ...thinScrollbarStyle,
  },
  head: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    columnGap: tokens.spacingHorizontalM,
    flexShrink: 0,
  },
  keep: { flexShrink: 0 },
  meta: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
});

/** `undefined` until the first answer. Read once, and again when the person presses Refresh; not each time the list is read. */
function useNoticeRecord(
  records: NoticeRecordSource | undefined,
  record: DocketingNotice['record'],
  round: number
): NoticeRecord | null | undefined {
  const [found, setFound] = React.useState<NoticeRecord | null | undefined>(undefined);
  const { table, id } = record ?? { table: '', id: '' };
  React.useEffect(() => {
    if (!id) return undefined;
    let current = true;
    void readNoticeRecord(records, { table, id }).then(answer => {
      if (current) setFound(answer);
    });
    return () => {
      current = false;
    };
  }, [records, table, id, round]);
  return found;
}

const NoticeRow: React.FC<{
  notice: DocketingNotice;
  round: number;
  records: NoticeRecordSource | undefined;
  onOpen: ((table: string, id: string) => void) | null;
  row: NoticeRowProps;
}> = ({ notice, round, records, onOpen, row }) => {
  const styles = useStyles();
  const textId = React.useId();
  const { record, text } = notice;
  const found = useNoticeRecord(records, record, round);
  const due = found ? dueText(found) : null;
  return (
    <NoticeFrame
      {...row}
      testId="docketing-notice"
      describedBy={textId}
      open={record && found && onOpen ? { label: OPEN_LABEL, onOpen: () => onOpen(record.table, record.id) } : null}
    >
      <div id={textId}>
        {record && found ? (
          <Text weight="semibold" block>
            {found.name ?? recordNoun(record.table)}
          </Text>
        ) : null}
        <Text block>{text}</Text>
        {due ? (
          <Text block className={styles.meta}>
            {due}
          </Text>
        ) : null}
        {record && found === null ? (
          <Text block className={styles.meta}>
            {RECORD_NOT_READ_TEXT}
          </Text>
        ) : null}
      </div>
    </NoticeFrame>
  );
};

export const DocketingNotices: React.FC<{
  notices: PendingNoticesState<DocketingNotice>;
  host: DocketingNoticesHost;
}> = ({ notices, host }) => {
  const styles = useStyles();
  const { items, reads, readFailed } = notices;
  const refreshButton = React.useRef<HTMLButtonElement>(null);
  const focus = useNoticeFocus(
    items,
    React.useCallback(() => refreshButton.current?.focus(), [])
  );
  const [openFailed, setOpenFailed] = React.useState(false);
  /** How often the person has pressed Refresh. */
  const [round, setRound] = React.useState(0);
  const [shown, setShown] = React.useState(NOTICES_STEP);
  const more = items.length > shown;

  const end = React.useRef<HTMLDivElement>(null);
  React.useEffect(() => {
    if (!more || !end.current) return undefined;
    const seen = new IntersectionObserver(entries => {
      if (entries.some(entry => entry.isIntersecting)) setShown(count => count + NOTICES_STEP);
    });
    seen.observe(end.current);
    return () => seen.disconnect();
    // `shown`: an end that is still in view after a step is observed anew, and steps on.
  }, [more, shown]);

  const { openRecord } = host;
  const open = openRecord
    ? async (table: string, id: string) => {
        setOpenFailed(false);
        try {
          await openRecord(table, id);
        } catch {
          console.warn('[docketing.openRecord] the record could not be opened', { table, id });
          setOpenFailed(true);
        }
      }
    : null;

  return (
    <div className={styles.root}>
      <div className={styles.head}>
        <Title3 as="h2">Notices</Title3>
        <Button
          ref={refreshButton}
          size="small"
          onClick={() => {
            setRound(count => count + 1);
            announceNoticesChanged();
          }}
        >
          Refresh
        </Button>
      </div>
      {openFailed ? (
        <MessageBar intent="error" className={styles.keep}>
          <MessageBarBody>{NOTICE_RECORD_NOT_OPENED_TEXT}</MessageBarBody>
        </MessageBar>
      ) : null}
      {readFailed ? (
        <MessageBar intent="error" className={styles.keep}>
          <MessageBarBody>{NOTICES_FAILED_TEXT}</MessageBarBody>
        </MessageBar>
      ) : null}
      {reads === 0 ? <Spinner size="small" label="Reading your notices..." /> : null}
      {reads > 0 && !readFailed && items.length === 0 ? <Text>{NO_NOTICES_TEXT}</Text> : null}
      {items.length > 0 ? (
        <NoticeItems
          notices={notices}
          focus={focus}
          shown={shown}
          renderNotice={(notice, row) => (
            <NoticeRow
              notice={notice}
              round={round}
              records={host.records}
              onOpen={open ? (table, id) => void open(table, id) : null}
              row={row}
            />
          )}
        />
      ) : null}
      {more ? (
        <div ref={end} className={styles.keep} data-testid="docketing-notices-more">
          <Spinner size="tiny" aria-label="Showing more" />
        </div>
      ) : null}
    </div>
  );
};
