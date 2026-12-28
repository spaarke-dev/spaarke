/**
 * DocketReviewQueueWidgetNotices - the person's notices about docket suggestions, shown above the review queue
 * (spaarke-rules-engine-r1 task 600). Reading, dismissing and keyboard focus are `pendingNotices`.
 *
 * A row is shown only when it is one of this screen's notices; every other row is left as it is (the Docketing screen's Notices view
 * shows those, task 609). A notice carries ids and codes: the words are the screen's copy of the server's fixed text, and the IP
 * right's name is read as the signed-in user. When it cannot be read, the text stands alone, with no name and no link.
 *
 * A failed read is one sentence; the queue below does not depend on it.
 *
 * ADR-021: Fluent v9 and tokens only.
 */
import * as React from 'react';
import { MessageBar, MessageBarBody, Text, makeStyles, tokens } from '@fluentui/react-components';
import { candidateNotices, type ReviewNotice } from './DocketReviewQueueWidgetModel';
import { useName } from './DocketReviewQueueWidgetNames';
import type { ReviewQueueService } from './DocketReviewQueueWidgetService';
import { OPEN_RIGHT_LABEL, type ReviewHost } from './DocketReviewCard';
import {
  NoticeFrame,
  NoticeItems,
  useNoticeFocus,
  usePendingNotices,
  type NoticeRowProps,
  type PendingNoticesState,
} from './pendingNotices';

export const NOTICES_LABEL = 'Notices';
export const NOTICES_NOT_READ_TEXT = 'Your notices about suggestions could not be read.';

export type ReviewNoticesState = PendingNoticesState<ReviewNotice>;

export const useReviewNotices = (service: ReviewQueueService): ReviewNoticesState =>
  usePendingNotices(service, candidateNotices);

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalS, flexShrink: 0, minWidth: 0 },
});

const NoticeRow: React.FC<{ notice: ReviewNotice; host: ReviewHost; row: NoticeRowProps }> = ({
  notice,
  host,
  row,
}) => {
  const textId = React.useId();
  const { rightId } = notice;
  const { openRecord } = host;
  const rightName = useName(rightId, () => host.names.right(rightId as string));
  return (
    <NoticeFrame
      {...row}
      testId="docket-review-notice"
      describedBy={textId}
      open={
        rightId && rightName && openRecord
          ? { label: OPEN_RIGHT_LABEL, onOpen: () => void openRecord('sprk_ipright', rightId) }
          : null
      }
    >
      {rightName ? <Text weight="semibold">{rightName}</Text> : null}
      <Text id={textId}>{notice.text}</Text>
    </NoticeFrame>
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
  const focus = useNoticeFocus(items, onLastGone);
  if (!readFailed && items.length === 0) return null;
  return (
    <section className={styles.root} aria-label={NOTICES_LABEL}>
      {readFailed ? (
        <MessageBar intent="warning">
          <MessageBarBody>{NOTICES_NOT_READ_TEXT}</MessageBarBody>
        </MessageBar>
      ) : null}
      {items.length > 0 ? (
        <NoticeItems
          notices={notices}
          focus={focus}
          renderNotice={(notice, row) => <NoticeRow notice={notice} host={host} row={row} />}
        />
      ) : null}
    </section>
  );
};
