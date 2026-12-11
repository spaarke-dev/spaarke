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
 *     focus is in an iframe inside a dialog container (`role="dialog"` or
 *     `aria-modal="true"`), such as a Dataverse `Xrm.Navigation.navigateTo`
 *     dialog. Focus in any other iframe (the Navigator side pane, a Copilot
 *     pane, a web resource) or in another app does not pause the poll.
 *   - The dialog rule clears on window focus, or when the dialog's iframe is
 *     removed or leaves its dialog container (checked on every suspended tick,
 *     because a browser may not fire `focus` when a focused iframe is removed).
 *   - The first poll of each mount or id change runs unless the tab is hidden
 *     or `paused` is true; the dialog rule applies from the next tick, so a
 *     timeline that mounts while focus is in another frame is not left blank.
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
/** Floor for the suspended re-check, so a tiny `pollIntervalMs` cannot spin the timer while nothing polls. */
const MIN_SUSPENDED_RECHECK_MS = 1000;
/** An element inside one of these is "under a dialog" (a `navigateTo` dialog, a Fluent/SprkModal dialog surface). */
const DIALOG_CONTAINER_SELECTOR = '[role="dialog"],[aria-modal="true"]';

/** The iframe `el`, when it is an iframe inside a dialog container; otherwise null. */
function dialogFrameOf(el: Element | null | undefined): HTMLIFrameElement | null {
  if (!el || el.tagName !== 'IFRAME') return null;
  return el.closest(DIALOG_CONTAINER_SELECTOR) ? (el as HTMLIFrameElement) : null;
}

/** True while the dialog iframe that took focus is still in the document and still inside a dialog container. */
function isStillDialogFrame(frame: HTMLIFrameElement): boolean {
  return frame.isConnected && frame.closest(DIALOG_CONTAINER_SELECTOR) !== null;
}

export interface UseRegardingPollOptions {
  entityType: string;
  id: string;
  authenticatedFetch: AuthenticatedFetchFn;
  bffBaseUrl?: string;
  /** Base cadence, default 5000ms (NFR-07). Prop-overridable per `CommunicationTimelineRegardingModeProps.pollIntervalMs`. */
  pollIntervalMs?: number;
  onLoading: () => void;
  onGroups: (groups: RegardingThreadGroup[]) => void;
  /**
   * Called with the raw read on every successful poll, right after `onGroups`. For a host that renders from the
   * unmapped read (the Conversation Panel's bounded preview). Optional; without it behaviour is unchanged.
   */
  onResult?: (result: IRegardingReadResultDto) => void;
  onError?: (error: unknown) => void;
  /** Set false to suspend polling entirely (e.g. missing entityType/id). Default true. */
  enabled?: boolean;
  /**
   * Set true while a host-owned modal covers the timeline and the dialog-frame signal cannot see it
   * (an in-page dialog keeps focus in this document, not in a dialog's iframe). No poll is made while true; turning it false polls at once.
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
      const attachmentIds = m.attachments.map(a => a.communicationAttachmentId).join(',');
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
    onResult,
    onError,
    enabled = true,
    paused = false,
  } = options;

  // Latest callbacks, so a host passing unstable callbacks cannot restart the schedule (and its backoff) each render.
  const handlersRef = React.useRef({ onLoading, onGroups, onResult, onError });
  handlersRef.current = { onLoading, onGroups, onResult, onError };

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
    const suspendedRecheckMs = Math.max(pollIntervalMs, MIN_SUSPENDED_RECHECK_MS);

    let cancelled = false;
    let inFlight = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let blurCheck: ReturnType<typeof setTimeout> | undefined;
    let lastSignature: string | undefined;
    let unchangedPolls = 0;
    let wasSuspended = false;
    let firstPollStarted = false;
    // The dialog iframe holding focus (a navigateTo dialog), if any. Focus in any other frame does not pause.
    let dialogFrame: HTMLIFrameElement | null = hasDocument ? dialogFrameOf(document.activeElement) : null;

    const isUnderDialog = (): boolean => {
      // The dialog may close without a window `focus` event (its focused iframe is removed): clear it here.
      if (dialogFrame && !isStillDialogFrame(dialogFrame)) dialogFrame = null;
      return dialogFrame !== null;
    };

    // The first poll of each mount / id change skips the dialog rule, so the timeline is never left blank.
    const isSuspended = (): boolean =>
      paused || (hasDocument && document.hidden) || (firstPollStarted && isUnderDialog());

    // `cancelled` is set by the effect cleanup while a poll is awaited; reading it through a function keeps the type the
    // checker's narrowing from the checks at the top of `run` (which cannot see that write) off the check after the await.
    const isCancelled = (): boolean => cancelled;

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
        handlersRef.current.onResult?.(result);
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
        schedule(suspendedRecheckMs); // keep checking, so a missed resume event cannot stall the loop
        return;
      }
      if (wasSuspended) {
        wasSuspended = false;
        unchangedPolls = 0;
      }
      firstPollStarted = true;
      await pollOnce();
      if (isCancelled()) return;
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
      if (blurCheck !== undefined) clearTimeout(blurCheck);
      blurCheck = undefined;
      dialogFrame = null;
      resume();
    };
    const handleBlur = () => {
      if (!hasDocument) return;
      if (blurCheck !== undefined) clearTimeout(blurCheck);
      // Read the newly focused element on the next task, once focus has settled in the frame that took it.
      blurCheck = setTimeout(() => {
        blurCheck = undefined;
        if (cancelled) return;
        dialogFrame = dialogFrameOf(document.activeElement);
      }, 0);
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
      if (blurCheck !== undefined) clearTimeout(blurCheck);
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
