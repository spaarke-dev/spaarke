/**
 * DocketingWidget - the Docketing workspace (spaarke-rules-engine-r1 task 609, issue #4477): the person's rules notices, and the
 * suggested Actions that wait for a review (task 600's queue, as it is). LegalWorkspace's `docketing` section renders it; it is also
 * registered as the workspace widget type `docketing`.
 *
 * It takes no mount data and decides no access: the routes answer as the caller, and records are read as the signed-in user.
 *
 * Suggested Actions is mounted on its first visit and stays, so that a correction typed there survives a look at the notices.
 * With such a correction the workspace opens on it again.
 *
 * ADR-021: Fluent v9 and tokens only. ADR-028: the session's authenticated fetch. React 19, NOT PCF-safe.
 */
import * as React from 'react';
import { CounterBadge, Tab, TabList, makeStyles, tokens } from '@fluentui/react-components';
import { createXrmNavigationService, getXrm } from '@spaarke/ui-components';
import { useAiSession } from '../../providers/useAiSession';
import type { WorkspaceWidgetProps } from '../../types/widget-types';
import { DocketReviewQueueWidget, DOCKET_REVIEW_QUEUE_WIDGET_TYPE } from './DocketReviewQueueWidget';
import { suggestionToResume } from './DocketReviewQueueWidgetDrafts';
import { candidateNotices } from './DocketReviewQueueWidgetModel';
import { createReviewQueueService } from './DocketReviewQueueWidgetService';
import { DocketingNotices, type DocketingNoticesHost } from './DocketingNotices';
import { docketingNotices, rulesNotices, type NoticeRecordSource } from './DocketingNoticesModel';
import { usePendingNotices } from './pendingNotices';

export const NOTICES_TAB_LABEL = 'Notices';
export const SUGGESTED_ACTIONS_TAB_LABEL = 'Suggested Actions';

type View = 'notices' | 'suggested';

/** "1 notice", "3 notices": what a count says to a screen reader. */
const noticeCountLabel = (count: number): string => `${count} ${count === 1 ? 'notice' : 'notices'}`;

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    width: '100%',
    height: '100%',
    minWidth: 0,
    minHeight: 0,
    boxSizing: 'border-box',
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
  },
  tabs: { flexShrink: 0, borderBottom: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}` },
  tab: { display: 'inline-flex', alignItems: 'center', columnGap: tokens.spacingHorizontalXS },
  panel: { flex: '1 1 auto', minWidth: 0, minHeight: 0 },
  away: { display: 'none' },
});

const TabText: React.FC<{ label: string; count: number }> = ({ label, count }) => {
  const styles = useStyles();
  return (
    <span className={styles.tab}>
      {label}
      {count > 0 ? (
        <CounterBadge size="small" color="brand" count={count} aria-label={noticeCountLabel(count)} />
      ) : null}
    </span>
  );
};

export const DocketingWidget: React.FC<WorkspaceWidgetProps<unknown>> = ({ className }) => {
  const styles = useStyles();
  const id = React.useId();
  const { authenticatedFetch, bffBaseUrl } = useAiSession();
  const [view, setView] = React.useState<View>(() => (suggestionToResume() ? 'suggested' : 'notices'));
  const suggestedVisited = React.useRef(false);
  if (view === 'suggested') suggestedVisited.current = true;

  const service = React.useMemo(
    () => createReviewQueueService({ fetch: authenticatedFetch, baseUrl: bffBaseUrl }),
    [authenticatedFetch, bffBaseUrl]
  );
  // One read for both views' counts. The Notices view shows its part; the queue reads and shows the other part itself.
  const all = usePendingNotices(service, rulesNotices);
  const items = React.useMemo(() => docketingNotices(all.items), [all.items]);
  const suggested = React.useMemo(() => candidateNotices(all.items).length, [all.items]);

  // A number that could not be confirmed is not shown.
  const shownCount = (count: number): number => (all.readFailed ? 0 : count);

  const host = React.useMemo<DocketingNoticesHost>(() => {
    const xrm = getXrm();
    const navigation = xrm ? createXrmNavigationService() : null;
    return {
      records: xrm?.WebApi as NoticeRecordSource | undefined,
      openRecord: navigation?.openRecordModal
        ? (table, recordId) => navigation.openRecordModal?.(table, recordId)
        : undefined,
    };
  }, []);

  const panel = (of: View) => ({
    role: 'tabpanel',
    id: `${id}-${of}-panel`,
    'aria-labelledby': `${id}-${of}`,
    className: view === of ? styles.panel : styles.away,
  });

  return (
    <div className={className ? `${styles.root} ${className}` : styles.root} data-testid="docketing-widget">
      <TabList
        className={styles.tabs}
        aria-label="Docketing"
        selectedValue={view}
        onTabSelect={(_, data) => setView(data.value as View)}
      >
        <Tab value="notices" id={`${id}-notices`} aria-controls={`${id}-notices-panel`}>
          <TabText label={NOTICES_TAB_LABEL} count={shownCount(items.length)} />
        </Tab>
        <Tab value="suggested" id={`${id}-suggested`} aria-controls={`${id}-suggested-panel`}>
          <TabText label={SUGGESTED_ACTIONS_TAB_LABEL} count={shownCount(suggested)} />
        </Tab>
      </TabList>
      <div {...panel('notices')}>
        <DocketingNotices notices={{ ...all, items }} host={host} />
      </div>
      <div {...panel('suggested')}>
        {suggestedVisited.current ? (
          <DocketReviewQueueWidget data={null} widgetType={DOCKET_REVIEW_QUEUE_WIDGET_TYPE} />
        ) : null}
      </div>
    </div>
  );
};

export default DocketingWidget;
