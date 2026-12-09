/**
 * useRegardingPoll.ts
 *
 * Poll loop driving regarding mode's `<CommunicationTimeline mode="regarding" />`
 * (R2 task 020, FR-03). Mirrors `useThreadPoll.ts`'s cadence/visibility/
 * overlap-guard idiom (per the task's design-decision note: "reuse the R1
 * useThreadPoll cadence pattern if polling the grouped view"), adapted for
 * the `by-regarding` endpoint's shape:
 *   - No `since` cursor — the endpoint has no incremental mode; every tick
 *     re-fetches the full regarding-record snapshot (task 010 has no
 *     `since`/`top` params on `by-regarding`, unlike the per-thread read).
 *   - No unread count — unread state is a thread-id-mode concept (a single
 *     thread's last-seen watermark); the grouped, multi-thread view has no
 *     equivalent surface in this task.
 *
 * Cadence (bff-performance-r1 task 034, FR-04, decision R3):
 *   - Polls every `pollIntervalMs` (default 5000ms, NFR-07) while the returned
 *     list keeps changing.
 *   - After 3 consecutive unchanged polls (a failed poll counts as unchanged)
 *     it backs off to 30000ms (never below `pollIntervalMs`).
 *   - It returns to the base interval, with an immediate poll, when the list
 *     changes, when the tab becomes visible, when the page regains focus, when
 *     `paused` turns false, or on `notifyUserAction()` while backed off.
 *   - "Changed" compares the list's ids and stamps (thread ids and counts,
 *     message ids, sent/created stamps, attachment ids). The read model carries
 *     no modified stamp, and this task adds no BFF field.
 *   - No poll is made while the tab is hidden, while `paused` is true, or while
 *     the page does not have focus. The focus check covers a Dataverse
 *     `Xrm.Navigation.navigateTo` dialog, whose iframe takes focus from this
 *     document; it clears again when focus returns.
 *
 * Requirements carried over from `useThreadPoll`:
 *   - Configurable interval, default 5000ms (NFR-07).
 *   - Pauses while `document.hidden` (Page Visibility API).
 *   - Resumes promptly on focus/visibility-regain.
 *   - Guards overlapping in-flight polls.
 *   - Cleans up the timer + listeners on unmount.
 *
 * React-16.14-safe (ADR-022 — `Spaarke.UI.Components` ships into PCF): only
 * `useEffect`/`useCallback`/`useRef`, no React-18-only APIs.
 */
import * as React from 'react';
import type { AuthenticatedFetchFn } from '../../../services/EntityCreationService';
import { readByRegarding, type IRegardingReadResultDto } from '../../../services/communicationTimelineApi';
import { mapRegardingReadResultToGroups } from '../CommunicationTimeline.buildTimeline';
import type { RegardingThreadGroup } from '../CommunicationTimeline.types';

/** Consecutive unchanged polls before the cadence backs off. */
const UNCHANGED_POLLS_BEFORE_BACKOFF = 3;
/** Backed-off cadence (never lower than the caller's `pollIntervalMs`). */
const BACKED_OFF_INTERVAL_MS = 30000;

export interface UseRegardingPollOptions {
  entityType: string;
  id: string;
  authenticatedFetch: AuthenticatedFetchFn;
  bffBaseUrl?: string;
  /** Base cadence, default 5000ms (NFR-07). Prop-overridable per `CommunicationTimelineRegardingModeProps.pollIntervalMs`. */
  pollIntervalMs?: number;
  onLoading: () => void;
  onGroups: (groups: RegardingThreadGroup[]) => void;
  onError?: (error: unknown) => void;
  /** Set false to suspend polling entirely (e.g. missing entityType/id). Default true. */
  enabled?: boolean;
  /**
   * Set true while a host-owned modal covers the timeline and the page-focus signal cannot see it
   * (an in-page dialog keeps focus in this document). No poll is made while true; turning it false polls at once.
   * Default false.
   */
  paused?: boolean;
}

export interface UseRegardingPollResult {
  /** Triggers an out-of-band re-fetch immediately. */
  pollNow: () => void;
  /**
   * Call on a user action in the timeline. While the cadence is backed off it returns to the base interval and
   * polls at once; otherwise it does nothing, so a burst of actions cannot cause a burst of polls.
   */
  notifyUserAction: () => void;
}

/**
 * Signature of the returned list: thread ids and counts, message ids, sent/created stamps and attachment ids.
 * Two reads with the same signature are "unchanged" for cadence purposes.
 */
function regardingSignature(result: IRegardingReadResultDto): string {
  const parts: string[] = [];
  for (const thread of result.threads) {
    parts.push(`t:${thread.threadId}:${thread.count}`);
    for (const m of thread.messages) {
      const attachmentIds = (m.attachments ?? []).map(a => a.communicationAttachmentId).join(',');
      parts.push(`m:${m.messageId}:${m.sentAt ?? ''}:${m.createdOn ?? ''}:${attachmentIds}`);
    }
  }
  return parts.join('|');
}

export function useRegardingPoll(options: UseRegardingPollOptions): UseRegardingPollResult {
  const {
    entityType,
    id,
    authenticatedFetch,
    bffBaseUrl,
    pollIntervalMs = 5000,
    onLoading,
    onGroups,
    onError,
    enabled = true,
    paused = false,
  } = options;

  // Latest callbacks, so a host passing unstable callbacks cannot restart the schedule (and its backoff) each render.
  const handlersRef = React.useRef({ onLoading, onGroups, onError });
  handlersRef.current = { onLoading, onGroups, onError };

  const runRef = React.useRef<() => void>(() => undefined);
  const userActionRef = React.useRef<() => void>(() => undefined);

  React.useEffect(() => {
    if (!enabled || !entityType || !id) {
      runRef.current = () => undefined;
      userActionRef.current = () => undefined;
      return undefined;
    }

    const hasDocument = typeof document !== 'undefined';
    const hasWindow = typeof window !== 'undefined';
    const backedOffMs = Math.max(pollIntervalMs, BACKED_OFF_INTERVAL_MS);

    let cancelled = false;
    let inFlight = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let lastSignature: string | undefined;
    let unchangedPolls = 0;
    let wasSuspended = false;
    // A focused child frame (a navigateTo dialog) is not "this page"; start unfocused if one already holds focus.
    let pageFocused = !(hasDocument && document.activeElement && document.activeElement.tagName === 'IFRAME');

    const isSuspended = (): boolean => paused || !pageFocused || (hasDocument && document.hidden);

    const schedule = (delayMs: number) => {
      if (timer !== undefined) clearTimeout(timer);
      timer = setTimeout(() => void run(), delayMs);
    };

    const pollOnce = async () => {
      inFlight = true;
      handlersRef.current.onLoading();
      try {
        const result = await readByRegarding(entityType, id, { authenticatedFetch, bffBaseUrl });
        if (cancelled) return;
        const signature = regardingSignature(result);
        if (signature === lastSignature) {
          unchangedPolls += 1;
        } else {
          lastSignature = signature;
          unchangedPolls = 0;
        }
        handlersRef.current.onGroups(mapRegardingReadResultToGroups(result));
      } catch (err) {
        if (cancelled) return;
        unchangedPolls += 1; // a failing endpoint backs off too
        handlersRef.current.onError?.(err);
      } finally {
        inFlight = false;
      }
    };

    async function run(): Promise<void> {
      if (cancelled || inFlight) return; // the in-flight poll schedules the next one when it settles
      if (isSuspended()) {
        wasSuspended = true;
        schedule(pollIntervalMs); // keep checking, so a missed resume event cannot stall the loop
        return;
      }
      if (wasSuspended) {
        wasSuspended = false;
        unchangedPolls = 0;
      }
      await pollOnce();
      if (cancelled) return;
      schedule(unchangedPolls >= UNCHANGED_POLLS_BEFORE_BACKOFF ? backedOffMs : pollIntervalMs);
    }

    // Back to the base cadence with an immediate poll.
    const resume = () => {
      if (cancelled) return;
      unchangedPolls = 0;
      void run();
    };

    const handleVisibility = () => {
      if (hasDocument && !document.hidden) resume();
    };
    const handleFocus = () => {
      pageFocused = true;
      resume();
    };
    const handleBlur = () => {
      pageFocused = false;
    };

    runRef.current = () => void run();
    userActionRef.current = () => {
      if (unchangedPolls >= UNCHANGED_POLLS_BEFORE_BACKOFF) resume();
    };

    void run();

    if (hasDocument) document.addEventListener('visibilitychange', handleVisibility);
    if (hasWindow) {
      window.addEventListener('focus', handleFocus);
      window.addEventListener('blur', handleBlur);
    }

    return () => {
      cancelled = true;
      if (timer !== undefined) clearTimeout(timer);
      if (hasDocument) document.removeEventListener('visibilitychange', handleVisibility);
      if (hasWindow) {
        window.removeEventListener('focus', handleFocus);
        window.removeEventListener('blur', handleBlur);
      }
    };
  }, [enabled, entityType, id, pollIntervalMs, paused, authenticatedFetch, bffBaseUrl]);

  const pollNow = React.useCallback(() => {
    runRef.current();
  }, []);

  const notifyUserAction = React.useCallback(() => {
    userActionRef.current();
  }, []);

  return { pollNow, notifyUserAction };
}
