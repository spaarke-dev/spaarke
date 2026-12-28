/**
 * DocketReviewQueueWidget.tsx
 *
 * Direct-widget mount of the docket review queue and its review card (spaarke-rules-engine-r1 task 600), registered as the SpaarkeAi
 * workspace widget type `docket-review-queue` in `register-workspace-widgets.ts`.
 *
 * The widget takes no mount data and decides no access: the review queue routes read and write everything as the caller.
 *
 * This file's only job is to resolve the host slots: the routes' client over the session's authenticated fetch (ADR-028), the names read
 * as the signed-in user through Xrm.WebApi, the person picker, the record dialogs and the way to a right's timeline. ADR-022: React 19,
 * NOT PCF-safe. ADR-021: tokens only.
 */
import * as React from 'react';
import { makeStyles } from '@fluentui/react-components';
import { createXrmNavigationService, getCurrentUserId, getXrm } from '@spaarke/ui-components';
import { useAiSession } from '../../providers/useAiSession';
import { useOptionalPaneEventBus } from '../../events/PaneEventBusContext';
import { useOptionalDispatchPaneEvent } from '../../events/useDispatchPaneEvent';
import type { WorkspaceWidgetProps } from '../../types/widget-types';
import { DOCKET_TIMELINE_WIDGET_TYPE } from './DocketTimelineWidget';
import { createReviewQueueService } from './DocketReviewQueueWidgetService';
import { createReviewNames, type ReviewNameSource } from './DocketReviewQueueWidgetNames';
import { DocketReviewQueueWidgetView } from './DocketReviewQueueWidgetView';
import type { ReviewHost } from './DocketReviewCard';

/** The registered type string (ADR-039 Path C: surface identity stays in code). */
export const DOCKET_REVIEW_QUEUE_WIDGET_TYPE = 'docket-review-queue';

export interface DocketReviewQueueWidgetProps extends WorkspaceWidgetProps<unknown> {
  /** The person picker of "reassign". The default is the Dataverse person lookup. */
  pickReviewer?: ReviewHost['pickReviewer'];
}

/** Enabled people, not application users. The server decides whether the one picked can review the right. */
const PEOPLE_FILTER =
  '<filter><condition attribute="isdisabled" operator="eq" value="0"/>' +
  '<condition attribute="applicationid" operator="null"/></filter>';

const bare = (id: string): string => id.replace(/[{}]/g, '').toLowerCase();

interface LookupUtility {
  lookupObjects(options: Record<string, unknown>): Promise<{ id: string }[] | undefined>;
}

/**
 * The Dataverse person lookup: the chosen person's id, or null when the person chose nobody. It rejects when the list could not be
 * opened. Xrm is called here and not through the shared navigation adapter, whose `openLookup` answers a failure as it does a cancel.
 */
async function pickPerson(): Promise<string | null> {
  const utility = getXrm('lookupObjects')?.Utility as LookupUtility | undefined;
  if (!utility) throw new Error('The person lookup is not available.');
  const picked = await utility.lookupObjects({
    entityTypes: ['systemuser'],
    defaultEntityType: 'systemuser',
    allowMultiSelect: false,
    filters: [{ entityLogicalName: 'systemuser', filterXml: PEOPLE_FILTER }],
  });
  return picked && picked.length > 0 ? bare(picked[0].id) : null;
}

const useStyles = makeStyles({
  host: { width: '100%', height: '100%', minWidth: 0, minHeight: 0, boxSizing: 'border-box' },
});

export const DocketReviewQueueWidget: React.FC<DocketReviewQueueWidgetProps> = ({ className, pickReviewer }) => {
  const styles = useStyles();
  const { authenticatedFetch, bffBaseUrl } = useAiSession();
  const dispatch = useOptionalDispatchPaneEvent();
  const hasBus = useOptionalPaneEventBus() !== null;

  const service = React.useMemo(
    () => createReviewQueueService({ fetch: authenticatedFetch, baseUrl: bffBaseUrl }),
    [authenticatedFetch, bffBaseUrl]
  );
  const xrm = React.useMemo(() => {
    const context = getXrm();
    const navigation = context ? createXrmNavigationService() : null;
    const userId = getCurrentUserId();
    return {
      names: createReviewNames(context?.WebApi as ReviewNameSource | undefined),
      navigation,
      currentUserId: userId ? bare(userId) : null,
    };
  }, []);

  const host = React.useMemo<ReviewHost>(() => {
    const { navigation } = xrm;
    return {
      service,
      names: xrm.names,
      currentUserId: xrm.currentUserId,
      pickReviewer: pickReviewer ?? (navigation ? pickPerson : undefined),
      openRecord: navigation?.openRecordModal
        ? (entityName, id) => navigation.openRecordModal?.(entityName, id)
        : undefined,
      openTimeline: hasBus
        ? rightId =>
            dispatch('workspace', {
              type: 'widget_load',
              widgetType: DOCKET_TIMELINE_WIDGET_TYPE,
              widgetData: { rightId },
              displayName: 'Docket timeline',
            })
        : undefined,
    };
  }, [service, xrm, pickReviewer, hasBus, dispatch]);

  return (
    <div className={className ? `${styles.host} ${className}` : styles.host} data-testid="docket-review-queue-widget">
      <DocketReviewQueueWidgetView host={host} />
    </div>
  );
};

export default DocketReviewQueueWidget;
