/**
 * DocketReviewQueueWidgetNotices - the person's notices about docket suggestions, shown above the review queue
 * (spaarke-rules-engine-r1 task 600).
 *
 * The notification route returns the caller's own pending rows and nothing else. A row is shown only when it is one of this screen's
 * notices; every other row is left as it is. A notice carries ids and codes: the words are the screen's copy of the server's fixed text,
 * and the IP right's name is read as the signed-in user. When it cannot be read, the text stands alone, with no name and no link.
 *
 * A notice ends only when the person dismisses it. It stays, and says so, when the dismissal does not work. A failed read is one
 * sentence; the queue below does not depend on it.
 *
 * Keyboard focus that goes away with a notice moves to the next notice's button, else the one before, else to what follows the notices.
 *
 * ADR-021: Fluent v9 and tokens only.
 */
import * as React from 'react';
import { Button, MessageBar, MessageBarBody, Text, makeStyles, tokens } from '@fluentui/react-components';
import { candidateNotices, type ReviewNotice } from './DocketReviewQueueWidgetModel';
import { useName } from './DocketReviewQueueWidgetNames';
import type { ReviewQueueService } from './DocketReviewQueueWidgetService';
import { OPEN_RIGHT_LABEL, type ReviewHost } from './DocketReviewCard';

export const NOTICES_LABEL = 'Notices';
export const DISMISS_NOTICE_LABEL = 'Dismiss notice';
export const NOTICES_NOT_READ_TEXT = 'Your notices about suggestions could not be read.';
export const NOTICE_NOT_DISMISSED_TEXT = 'The notice could not be dismissed. Try again.';

export interface ReviewNoticesState {
  items: ReviewNotice[];
  readFailed: boolean;
  /** The notices whose dismissal is being sent. */
  sending: ReadonlySet<string>;
  /** The notices whose last dismissal did not work. */
  notDismissed: ReadonlySet<string>;
  dismiss(outboxRowId: string): void;
  refresh(): void;
}

const withId = (set: ReadonlySet<string>, id: string, present: boolean): ReadonlySet<string> => {
  const next = new Set(set);
  if (present) next.add(id);
  else next.delete(id);
  return next;
};

export function useReviewNotices(service: ReviewQueueService): ReviewNoticesState {
  const [items, setItems] = React.useState<ReviewNotice[]>([]);
  const [readFailed, setReadFailed] = React.useState(false);
  const [sending, setSending] = React.useState<ReadonlySet<string>>(new Set());
  const [notDismissed, setNotDismissed] = React.useState<ReadonlySet<string>>(new Set());
  const latestRead = React.useRef(0);
  /** Dismissed here: a read that was already on its way does not bring one back. */
  const ended = React.useRef(new Set<string>());
  /** Being sent. Held in a ref, so that a second click before the next render sends nothing. */
  const inFlight = React.useRef(new Set<string>());

  const refresh = React.useCallback(() => {
    const read = ++latestRead.current;
    void service.notices().then(result => {
      if (read !== latestRead.current) return;
      setReadFailed(!result.ok);
      if (result.ok) setItems(candidateNotices(result.value.items).filter(n => !ended.current.has(n.outboxRowId)));
    });
  }, [service]);

  React.useEffect(refresh, [refresh]);

  const dismiss = React.useCallback(
    (outboxRowId: string) => {
      if (inFlight.current.has(outboxRowId)) return;
      inFlight.current.add(outboxRowId);
      setSending(set => withId(set, outboxRowId, true));
      setNotDismissed(set => withId(set, outboxRowId, false));
      void service.dismissNotice(outboxRowId).then(result => {
        inFlight.current.delete(outboxRowId);
        setSending(set => withId(set, outboxRowId, false));
        // 404: it is not pending for this person any more, which is what the click asked for.
        if (result.ok || result.status === 404) {
          ended.current.add(outboxRowId);
          setItems(list => list.filter(n => n.outboxRowId !== outboxRowId));
        } else {
          setNotDismissed(set => withId(set, outboxRowId, true));
        }
      });
    },
    [service]
  );

  return { items, readFailed, sending, notDismissed, dismiss, refresh };
}

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalS, flexShrink: 0, minWidth: 0 },
  list: {
    listStyleType: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
  },
  notice: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'flex-start',
    rowGap: tokens.spacingVerticalXS,
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderRadius: tokens.borderRadiusMedium,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground2,
    overflowWrap: 'anywhere',
  },
  actions: {
    display: 'flex',
    flexWrap: 'wrap',
    columnGap: tokens.spacingHorizontalS,
    rowGap: tokens.spacingVerticalXXS,
  },
  failed: { color: tokens.colorPaletteRedForeground1 },
});

const NoticeRow: React.FC<{
  notice: ReviewNotice;
  host: ReviewHost;
  sending: boolean;
  failed: boolean;
  onDismiss: () => void;
}> = ({ notice, host, sending, failed, onDismiss }) => {
  const styles = useStyles();
  const textId = React.useId();
  const { rightId } = notice;
  const rightName = useName(rightId, () => host.names.right(rightId as string));
  return (
    <li className={styles.notice} data-testid="docket-review-notice">
      {rightName ? <Text weight="semibold">{rightName}</Text> : null}
      <Text id={textId}>{notice.text}</Text>
      {failed ? (
        <Text role="alert" className={styles.failed}>
          {NOTICE_NOT_DISMISSED_TEXT}
        </Text>
      ) : null}
      <div className={styles.actions}>
        {rightId && rightName && host.openRecord ? (
          <Button size="small" aria-describedby={textId} onClick={() => host.openRecord?.('sprk_ipright', rightId)}>
            {OPEN_RIGHT_LABEL}
          </Button>
        ) : null}
        <Button
          size="small"
          data-notice-dismiss=""
          aria-describedby={textId}
          disabledFocusable={sending}
          onClick={onDismiss}
        >
          {DISMISS_NOTICE_LABEL}
        </Button>
      </div>
    </li>
  );
};

export const NoticeList: React.FC<{
  notices: ReviewNoticesState;
  host: ReviewHost;
  /** Places focus when the last notice went away with it. */
  onLastGone: () => void;
}> = ({ notices, host, onLastGone }) => {
  const styles = useStyles();
  const { items, readFailed } = notices;
  const list = React.useRef<HTMLUListElement>(null);
  /** Where each notice stood when its dismissal was pressed. */
  const pressed = React.useRef(new Map<string, number>());

  React.useLayoutEffect(() => {
    const gone = Array.from(pressed.current).filter(([id]) => !items.some(n => n.outboxRowId === id));
    if (gone.length === 0) return;
    gone.forEach(([id]) => pressed.current.delete(id));
    // Only focus that went away with the notice is placed again; focus the person has moved since stays.
    if (document.activeElement && document.activeElement !== document.body) return;
    const buttons = list.current?.querySelectorAll<HTMLElement>('[data-notice-dismiss]');
    if (buttons && buttons.length > 0) buttons[Math.min(gone[0][1], buttons.length - 1)].focus();
    else onLastGone();
  }, [items, onLastGone]);

  if (!readFailed && items.length === 0) return null;
  return (
    <section className={styles.root} aria-label={NOTICES_LABEL}>
      {readFailed ? (
        <MessageBar intent="warning">
          <MessageBarBody>{NOTICES_NOT_READ_TEXT}</MessageBarBody>
        </MessageBar>
      ) : null}
      {items.length > 0 ? (
        <ul ref={list} className={styles.list}>
          {items.map((notice, at) => (
            <NoticeRow
              key={notice.outboxRowId}
              notice={notice}
              host={host}
              sending={notices.sending.has(notice.outboxRowId)}
              failed={notices.notDismissed.has(notice.outboxRowId)}
              onDismiss={() => {
                pressed.current.set(notice.outboxRowId, at);
                notices.dismiss(notice.outboxRowId);
              }}
            />
          ))}
        </ul>
      ) : null}
    </section>
  );
};
