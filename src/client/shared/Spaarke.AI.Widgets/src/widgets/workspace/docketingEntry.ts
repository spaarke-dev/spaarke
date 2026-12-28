/**
 * docketingEntry - what a host needs to offer the Docketing tab without loading it (spaarke-rules-engine-r1 task 609): its type and
 * name, and how many rules notices wait for the person.
 */
import * as React from 'react';
import { createReviewQueueService, type ReviewFetchFn } from './DocketReviewQueueWidgetService';
import { rulesNotices } from './DocketingNoticesModel';
import { usePendingNotices } from './pendingNotices';

export const DOCKETING_WIDGET_TYPE = 'docketing';
export const DOCKETING_LABEL = 'Docketing';

/** "1 notice", "3 notices": what a count says to a screen reader. */
export const noticeCountLabel = (count: number): string => `${count} ${count === 1 ? 'notice' : 'notices'}`;

/** How many rules notices wait for the person, in both views of the tab together; null when that is not known. */
export function useWaitingNoticeCount(session: {
  isAuthenticated: boolean;
  authenticatedFetch: ReviewFetchFn;
  bffBaseUrl: string;
}): number | null {
  const { isAuthenticated, bffBaseUrl } = session;
  // Always the session's current fetch, and a new one is no reason to read again.
  const latestFetch = React.useRef(session.authenticatedFetch);
  latestFetch.current = session.authenticatedFetch;
  // The session also says "not signed in" for the moment in which it renews its token: that is no reason to stop listening.
  const wasSignedIn = React.useRef(false);
  if (isAuthenticated) wasSignedIn.current = true;
  const signedIn = wasSignedIn.current;
  const service = React.useMemo(
    () =>
      signedIn && bffBaseUrl
        ? createReviewQueueService({ fetch: (input, init) => latestFetch.current(input, init), baseUrl: bffBaseUrl })
        : null,
    [signedIn, bffBaseUrl]
  );
  const { items, reads, readFailed } = usePendingNotices(service, rulesNotices);
  return reads === 0 || readFailed ? null : items.length;
}
