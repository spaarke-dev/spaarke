/**
 * useThreadPoll.ts
 *
 * ~5s poll loop (task 060, step 5 / NFR-07) driving `<CommunicationTimeline />`.
 * On each tick, calls `readThread` (+ `getUnreadCount` when the caller passes `onUnread`) and hands the results
 * back to the caller via `onMessages`/`onUnread` — this hook owns NO reducer
 * state itself (the component does), keeping it a plain, testable I/O loop.
 *
 * Requirements implemented here:
 *   - Configurable interval, default 5000ms.
 *   - Pauses while `document.hidden` (Page Visibility API) — a tick simply
 *     no-ops rather than calling the network.
 *   - Resumes promptly on focus/visibility-regain (an immediate poll fires
 *     rather than waiting for the next interval tick).
 *   - Guards overlapping in-flight polls — a delta tick is skipped if the previous
 *     poll hasn't resolved yet (bounds BFF load on slow responses). A FULL load
 *     (mount, thread change, `refresh()`) is never skipped: it supersedes the
 *     poll in flight, whose late answer (or failure) is then dropped. The same
 *     holds after the thread changes or the hook unmounts, so one thread's
 *     answer is never handed over as another's.
 *   - Cleans up the interval + listeners on unmount (no leak).
 *
 * React-16.14-safe (ADR-022 — `Spaarke.UI.Components` ships into PCF): only
 * `useEffect`/`useCallback`/`useRef`, no React-18-only APIs.
 */
import * as React from 'react';
import type { AuthenticatedFetchFn } from '../../../services/EntityCreationService';
import { readThread, getUnreadCount } from '../../../services/communicationTimelineApi';
import { mapThreadMessageDtoToTimelineMessage } from '../CommunicationTimeline.buildTimeline';
import type { TimelineMessage } from '../CommunicationTimeline.types';

export interface UseThreadPollOptions {
  threadId: string;
  authenticatedFetch: AuthenticatedFetchFn;
  bffBaseUrl?: string;
  /** Default 5000ms (NFR-07). Prop-overridable per `CommunicationTimelineProps.pollIntervalMs`. */
  pollIntervalMs?: number;
  /** Newest rendered `createdOn` — read fresh each tick so the hook never closes over a stale cursor. */
  sinceCursorRef: React.MutableRefObject<string | undefined>;
  /** Current last-seen watermark — read fresh each tick, same reasoning. */
  unreadSinceRef: React.MutableRefObject<string | undefined>;
  /**
   * Hands the polled messages back. `isInitialLoad` is `true` for the full,
   * cursor-less load that fires on mount AND whenever `threadId` changes — the
   * consumer MUST treat that batch as the AUTHORITATIVE set for the new thread
   * (replace, not merge), otherwise switching threads unions the new thread's
   * messages into the previous thread's (RB R3 UAT 2026-07-28). Delta ticks
   * (`false`) carry only messages newer than the cursor and are merged.
   */
  /** fm task 056: read only the messages privately about this record (the record's "Private · you and …" entry). */
  about?: { entityType: string; id: string };
  onMessages: (messages: TimelineMessage[], isInitialLoad: boolean) => void;
  /**
   * Receives the thread's unread count each tick. Optional: without it the hook does not call the unread-count
   * endpoint at all (ConversationView shows no badge, so fetching a count it would discard cost one BFF request per
   * tick and could fail the message load). #1906.
   */
  onUnread?: (unreadCount: number) => void;
  onError?: (error: unknown) => void;
  /** Set false to suspend polling entirely (e.g. missing threadId). Default true. */
  enabled?: boolean;
}

export interface UseThreadPollResult {
  /**
   * Triggers an out-of-band DELTA poll immediately (fetches only messages newer than the cursor and MERGES them).
   * Use after a send, where the goal is to surface the just-sent message. A delta poll canNOT remove a message that
   * the server has stopped returning (e.g. a soft-deleted one), because merge never deletes — use {@link refresh} for that.
   */
  pollNow: () => void;
  /**
   * Triggers a FULL reload immediately (fetches the whole thread with no `since` cursor and REPLACES the message list).
   * Use for the manual Refresh control and after a soft-delete, so rows the server no longer returns actually drop out
   * (round-8.4 UAT items 1/4/10 — a delta `pollNow` left deleted messages visible).
   */
  refresh: () => void;
}

export function useThreadPoll(options: UseThreadPollOptions): UseThreadPollResult {
  const {
    threadId,
    authenticatedFetch,
    bffBaseUrl,
    pollIntervalMs = 5000,
    sinceCursorRef,
    unreadSinceRef,
    onMessages,
    onUnread,
    onError,
    enabled = true,
    about,
  } = options;
  const aboutType = about?.entityType;
  const aboutId = about?.id;

  // Each started poll takes the next generation. Only the poll whose generation is still current may hand its answer
  // over; a full load, a thread change or unmount moves the generation on, so an older poll's late answer is dropped.
  const generationRef = React.useRef(0);
  // The generation of the poll in flight, or null when none is.
  const inFlightRef = React.useRef<number | null>(null);

  const poll = React.useCallback(
    async (isInitialLoad: boolean) => {
      // Guard overlapping polls: a delta tick waits its turn. A full load must not be lost (after a thread switch it is
      // the new thread's only load until the next tick), so it supersedes the poll in flight instead.
      if (inFlightRef.current !== null && !isInitialLoad) return;
      if (typeof document !== 'undefined' && document.hidden) return; // pause while tab hidden

      const generation = ++generationRef.current;
      const isCurrent = () => generationRef.current === generation;
      inFlightRef.current = generation;
      try {
        const since = isInitialLoad ? undefined : sinceCursorRef.current;
        const [threadResult, unreadResult] = await Promise.all([
          readThread(
            threadId,
            { since, about: aboutType && aboutId ? { entityType: aboutType, id: aboutId } : undefined },
            { authenticatedFetch, bffBaseUrl }
          ),
          onUnread
            ? getUnreadCount(threadId, { since: unreadSinceRef.current }, { authenticatedFetch, bffBaseUrl })
            : undefined,
        ]);

        if (!isCurrent()) return; // superseded, or its thread is no longer shown
        onMessages(threadResult.messages.map(mapThreadMessageDtoToTimelineMessage), isInitialLoad);
        if (onUnread && unreadResult) onUnread(unreadResult.unreadCount);
      } catch (err) {
        if (isCurrent()) onError?.(err);
      } finally {
        if (inFlightRef.current === generation) inFlightRef.current = null;
      }
    },
    [
      threadId,
      aboutType,
      aboutId,
      authenticatedFetch,
      bffBaseUrl,
      sinceCursorRef,
      unreadSinceRef,
      onMessages,
      onUnread,
      onError,
    ]
  );

  React.useEffect(() => {
    if (!enabled || !threadId) return undefined;

    let cancelled = false;

    void poll(true); // initial full load (no `since`)

    const intervalId = setInterval(() => {
      if (!cancelled) void poll(false);
    }, pollIntervalMs);

    const handleVisibilityOrFocus = () => {
      if (!cancelled && typeof document !== 'undefined' && !document.hidden) {
        void poll(false); // resume promptly rather than waiting for the next tick
      }
    };

    if (typeof document !== 'undefined') {
      document.addEventListener('visibilitychange', handleVisibilityOrFocus);
    }
    if (typeof window !== 'undefined') {
      window.addEventListener('focus', handleVisibilityOrFocus);
    }

    return () => {
      cancelled = true;
      // Drop any poll still in flight for this thread (or these options): its answer belongs to what is no longer shown.
      generationRef.current += 1;
      inFlightRef.current = null;
      clearInterval(intervalId);
      if (typeof document !== 'undefined') {
        document.removeEventListener('visibilitychange', handleVisibilityOrFocus);
      }
      if (typeof window !== 'undefined') {
        window.removeEventListener('focus', handleVisibilityOrFocus);
      }
    };
  }, [enabled, threadId, pollIntervalMs, poll]);

  const pollNow = React.useCallback(() => {
    void poll(false);
  }, [poll]);

  // Full reload (isInitialLoad=true → onMessages replaces, not merges). Removes soft-deleted rows the delta poll can't.
  const refresh = React.useCallback(() => {
    void poll(true);
  }, [poll]);

  return { pollNow, refresh };
}
