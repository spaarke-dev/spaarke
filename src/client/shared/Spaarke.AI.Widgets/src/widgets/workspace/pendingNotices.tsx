/**
 * pendingNotices - reading, showing and dismissing the person's rules notices, shared by the review queue (task 600) and the Docketing
 * notices (task 609) of spaarke-rules-engine-r1. Each view passes the function that selects its rows and the content of one row.
 *
 * The notification route returns the caller's own pending rows and nothing else. A notice ends only when the person dismisses it. It
 * stays, and says so, when the dismissal does not work.
 *
 * Keyboard focus that goes away with a notice moves to the next notice's button, else the one before, else to where the view says.
 *
 * ADR-021: Fluent v9 and tokens only.
 */
import * as React from 'react';
import { Button, Text, makeStyles, tokens } from '@fluentui/react-components';
import { announceNoticeDismissed, onNoticesChanged } from './noticesChanged';
import type { PendingNoticeItem } from './DocketReviewQueueWidgetModel';
import type { ReviewQueueService } from './DocketReviewQueueWidgetService';

export const DISMISS_NOTICE_LABEL = 'Dismiss notice';
export const NOTICE_NOT_DISMISSED_TEXT = 'The notice could not be dismissed. Try again.';

export type NoticesService = Pick<ReviewQueueService, 'notices' | 'dismissNotice'>;

export interface PendingNotice {
  outboxRowId: string;
}

export interface PendingNoticesState<N extends PendingNotice> {
  items: N[];
  /** The answered reads so far; 0 until the first one. */
  reads: number;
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

/** A row that is delivered twice is one notice. */
const once = (items: PendingNoticeItem[]): PendingNoticeItem[] =>
  Array.from(new Map(items.map(item => [item.outboxRowId, item])).values());

/** Nothing is read while there is no service. `select` must be a stable function. */
export function usePendingNotices<N extends PendingNotice>(
  service: NoticesService | null,
  select: (items: PendingNoticeItem[]) => N[]
): PendingNoticesState<N> {
  const [items, setItems] = React.useState<N[]>([]);
  const [reads, setReads] = React.useState(0);
  const [readFailed, setReadFailed] = React.useState(false);
  const [sending, setSending] = React.useState<ReadonlySet<string>>(new Set());
  const [notDismissed, setNotDismissed] = React.useState<ReadonlySet<string>>(new Set());
  const latestRead = React.useRef(0);
  /** Dismissed, here or in another view: a late answer does not bring one back. */
  const ended = React.useRef(new Set<string>());
  /** Being sent. Held in a ref, so that a second click before the next render sends nothing. */
  const inFlight = React.useRef(new Set<string>());

  const refresh = React.useCallback(() => {
    if (!service) return;
    const read = ++latestRead.current;
    void service.notices().then(result => {
      if (read !== latestRead.current) return;
      setReads(count => count + 1);
      setReadFailed(!result.ok);
      if (result.ok) setItems(select(once(result.value.items)).filter(n => !ended.current.has(n.outboxRowId)));
    });
  }, [service, select]);

  const drop = React.useCallback((outboxRowId: string) => {
    ended.current.add(outboxRowId);
    setItems(list => list.filter(n => n.outboxRowId !== outboxRowId));
  }, []);

  const onChanged = React.useCallback(
    (dismissed?: string) => {
      if (dismissed) drop(dismissed);
      refresh();
    },
    [drop, refresh]
  );

  React.useEffect(() => {
    refresh();
    return onNoticesChanged(onChanged);
  }, [refresh, onChanged]);

  const dismiss = React.useCallback(
    (outboxRowId: string) => {
      if (!service || inFlight.current.has(outboxRowId)) return;
      inFlight.current.add(outboxRowId);
      setSending(set => withId(set, outboxRowId, true));
      setNotDismissed(set => withId(set, outboxRowId, false));
      void service.dismissNotice(outboxRowId).then(result => {
        inFlight.current.delete(outboxRowId);
        setSending(set => withId(set, outboxRowId, false));
        // 404: it is not pending for this person any more, which is what the click asked for.
        if (result.ok || result.status === 404) {
          drop(outboxRowId);
          announceNoticeDismissed(outboxRowId, onChanged);
        } else {
          setNotDismissed(set => withId(set, outboxRowId, true));
        }
      });
    },
    [service, drop, onChanged]
  );

  return { items, reads, readFailed, sending, notDismissed, dismiss, refresh };
}

const useStyles = makeStyles({
  list: {
    listStyleType: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
    flexShrink: 0,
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

/** What the list gives each row for its dismissal. */
export interface NoticeRowProps {
  sending: boolean;
  failed: boolean;
  onDismiss: () => void;
}

/** One notice: its content, what went wrong with its dismissal, a way to its record when there is one, and Dismiss. */
export const NoticeFrame: React.FC<
  NoticeRowProps & {
    testId: string;
    /** The id of the element that describes the notice; the buttons point at it. */
    describedBy: string;
    open?: { label: string; onOpen: () => void } | null;
    children: React.ReactNode;
  }
> = ({ testId, describedBy, open, sending, failed, onDismiss, children }) => {
  const styles = useStyles();
  return (
    <li className={styles.notice} data-testid={testId}>
      {children}
      {failed ? (
        <Text role="alert" className={styles.failed}>
          {NOTICE_NOT_DISMISSED_TEXT}
        </Text>
      ) : null}
      <div className={styles.actions}>
        {open ? (
          <Button size="small" aria-describedby={describedBy} onClick={open.onOpen}>
            {open.label}
          </Button>
        ) : null}
        <Button
          size="small"
          data-notice-dismiss=""
          aria-describedby={describedBy}
          disabledFocusable={sending}
          onClick={onDismiss}
        >
          {DISMISS_NOTICE_LABEL}
        </Button>
      </div>
    </li>
  );
};

export interface NoticeFocus {
  list: React.RefObject<HTMLUListElement | null>;
  /** Notes where a notice stands when its dismissal is pressed. */
  pressed: (outboxRowId: string, at: number) => void;
}

/** For the component that stays while the list comes and goes. `onLastGone` places focus when the last notice went away with it. */
export function useNoticeFocus(items: PendingNotice[], onLastGone: () => void): NoticeFocus {
  const list = React.useRef<HTMLUListElement>(null);
  const places = React.useRef(new Map<string, number>());

  React.useLayoutEffect(() => {
    const gone = Array.from(places.current).filter(([id]) => !items.some(n => n.outboxRowId === id));
    if (gone.length === 0) return;
    gone.forEach(([id]) => places.current.delete(id));
    // Only focus that went away with the notice is placed again; focus the person has moved since stays.
    if (document.activeElement && document.activeElement !== document.body) return;
    const buttons = list.current?.querySelectorAll<HTMLElement>('[data-notice-dismiss]');
    if (buttons && buttons.length > 0) buttons[Math.min(gone[0][1], buttons.length - 1)].focus();
    else onLastGone();
  }, [items, onLastGone]);

  const pressed = React.useCallback((outboxRowId: string, at: number) => {
    places.current.set(outboxRowId, at);
  }, []);
  return React.useMemo(() => ({ list, pressed }), [pressed]);
}

export function NoticeItems<N extends PendingNotice>({
  notices,
  focus,
  shown,
  renderNotice,
}: {
  notices: PendingNoticesState<N>;
  focus: NoticeFocus;
  /** How many of them to show; all when it is not given. */
  shown?: number;
  renderNotice: (notice: N, row: NoticeRowProps) => React.ReactNode;
}): React.ReactElement {
  const styles = useStyles();
  return (
    <ul ref={focus.list} className={styles.list}>
      {notices.items.slice(0, shown).map((notice, at) => (
        <React.Fragment key={notice.outboxRowId}>
          {renderNotice(notice, {
            sending: notices.sending.has(notice.outboxRowId),
            failed: notices.notDismissed.has(notice.outboxRowId),
            onDismiss: () => {
              focus.pressed(notice.outboxRowId, at);
              notices.dismiss(notice.outboxRowId);
            },
          })}
        </React.Fragment>
      ))}
    </ul>
  );
}
