/**
 * useWorklistRefresh - the Worklist's "Check for new items": asks the BFF to run the Signal re-evaluation now, follows the run, and
 * reads the lists again when it ends.
 *
 * The run is the nightly job run on demand, for the whole tenant, as the evaluator (never the user); the BFF answers a click during a
 * run or within its 5-minute cooldown with the current state instead of a second run. So this hook never decides whether a run starts:
 * it shows what the route says. On mount it reads the state once (the "Last checked" time; a check another user asked for that is
 * still running is followed too; a nightly or admin run is not visible at mount, a click joins it). A run is followed by polling
 * `refreshStatus` every `REFRESH_POLL_MS` until it is no longer `running`, for at most `REFRESH_POLL_LIMIT_MS`. Nothing is persisted.
 *
 * No React 18-only API (shared with PCF hosts).
 */

import * as React from 'react';
import { WorklistRefreshError } from './worklistService';
import type { WorklistRefreshStatus, WorklistService } from './worklistService';

/** How often a run in progress is polled. */
export const REFRESH_POLL_MS = 3000;
/** How long a run is followed before the control stops waiting (the run goes on; the next read shows its result). */
export const REFRESH_POLL_LIMIT_MS = 10 * 60 * 1000;
/** Polls that fail in a row before the control stops following. */
const POLL_FAILURE_LIMIT = 3;

export const REFRESH_FAILED = "The check for new items didn't finish. The list shows the results of the last check.";
export const REFRESH_START_FAILED = "The check for new items couldn't be started. Try again shortly.";
export const REFRESH_UNAVAILABLE = 'Work items are checked nightly here. A check on demand is not available.';
export const REFRESH_LOST =
  'The check for new items is taking longer than expected. The list will show its results when you next refresh.';

export interface RefreshNotice {
  text: string;
  intent: 'warning' | 'info';
}

export interface UseWorklistRefresh {
  /** False when the service has no refresh methods: the host shows no control. */
  available: boolean;
  /** The last state the route returned; null before the first answer. */
  status: WorklistRefreshStatus | null;
  /** A check is being asked for or followed. */
  checking: boolean;
  /** What to tell the user about the last check, if anything. */
  notice: RefreshNotice | null;
  /** Ask for a check now. Ignored while one is being asked for or followed. */
  start: () => void;
}

/**
 * @param service   The worklist service (its `startRefresh` / `refreshStatus`).
 * @param onFinished Called when a followed run ends (any outcome) or a click is answered by the cooldown: read the lists again.
 */
export function useWorklistRefresh(service: WorklistService, onFinished: () => void): UseWorklistRefresh {
  const available = typeof service.startRefresh === 'function' && typeof service.refreshStatus === 'function';
  const [status, setStatus] = React.useState<WorklistRefreshStatus | null>(null);
  const [checking, setChecking] = React.useState(false);
  const [notice, setNotice] = React.useState<RefreshNotice | null>(null);

  // `gen` is the mount generation: every async answer checks it, so an answer from before a remount (the host rebuilt its service)
  // or after unmount changes nothing, and two poll loops never run at once. `following` is true while a start or a poll loop of
  // this generation is in flight (a second click is ignored); `timer` is the pending poll.
  const run = React.useRef({
    gen: 0,
    following: false,
    timer: undefined as ReturnType<typeof setTimeout> | undefined,
  });
  const finished = React.useRef(onFinished);
  finished.current = onFinished;

  const stop = React.useCallback((gen: number, next: RefreshNotice | null, reload: boolean) => {
    const r = run.current;
    if (r.gen !== gen) return;
    r.following = false;
    if (r.timer !== undefined) clearTimeout(r.timer);
    r.timer = undefined;
    setChecking(false);
    setNotice(next);
    if (reload) finished.current();
  }, []);

  const follow = React.useCallback(
    (gen: number) => {
      const r = run.current;
      const since = Date.now();
      let failures = 0;
      const tick = () => {
        r.timer = setTimeout(() => {
          r.timer = undefined;
          if (r.gen !== gen || !service.refreshStatus) return;
          service.refreshStatus().then(
            next => {
              if (r.gen !== gen || !r.following) return;
              failures = 0;
              setStatus(next);
              if (next.state === 'running') {
                if (Date.now() - since >= REFRESH_POLL_LIMIT_MS)
                  stop(gen, { text: REFRESH_LOST, intent: 'warning' }, false);
                else tick();
              } else {
                // Completed, failed, or idle (the run's window ended with no finish recorded): the lists may have changed either way.
                stop(gen, next.state === 'failed' ? { text: REFRESH_FAILED, intent: 'warning' } : null, true);
              }
            },
            () => {
              if (r.gen !== gen || !r.following) return;
              failures += 1;
              if (failures >= POLL_FAILURE_LIMIT) stop(gen, { text: REFRESH_LOST, intent: 'warning' }, false);
              else tick();
            }
          );
        }, REFRESH_POLL_MS);
      };
      tick();
    },
    [service, stop]
  );

  // Mount: the "Last checked" time, and a check another user asked for that is still running is followed. A nightly or admin run
  // reads as `running` only after a click (POST joins it), not here.
  React.useEffect(() => {
    const r = run.current;
    r.gen += 1;
    const gen = r.gen;
    // A remount starts clean: whatever the previous generation was following is read again below.
    r.following = false;
    setChecking(false);
    if (available && service.refreshStatus) {
      service.refreshStatus().then(
        next => {
          if (r.gen !== gen) return;
          setStatus(next);
          if (next.state === 'running' && !r.following) {
            r.following = true;
            setChecking(true);
            follow(gen);
          }
        },
        () => {
          // The time is an extra: without it the control still works, and a click reports its own failure.
        }
      );
    }
    return () => {
      r.gen += 1;
      r.following = false;
      if (r.timer !== undefined) clearTimeout(r.timer);
      r.timer = undefined;
    };
  }, [available, service, follow]);

  const start = React.useCallback(() => {
    const r = run.current;
    if (!available || !service.startRefresh || r.following) return;
    const gen = r.gen;
    r.following = true;
    setChecking(true);
    setNotice(null);
    service.startRefresh().then(
      next => {
        if (r.gen !== gen) return;
        setStatus(next);
        if (next.state === 'running') {
          follow(gen);
        } else {
          // The cooldown answered: nothing new ran, but the lists are read again so the click still shows the latest.
          stop(
            gen,
            next.state === 'failed'
              ? { text: REFRESH_FAILED, intent: 'warning' }
              : { text: refreshCooldownText(next.nextRefreshAvailableOn), intent: 'info' },
            true
          );
        }
      },
      err => {
        if (r.gen !== gen) return;
        const unavailable = err instanceof WorklistRefreshError && err.httpStatus === 409;
        stop(
          gen,
          { text: unavailable ? REFRESH_UNAVAILABLE : REFRESH_START_FAILED, intent: unavailable ? 'info' : 'warning' },
          false
        );
      }
    );
  }, [available, service, follow, stop]);

  return { available, status, checking, notice, start };
}

/** What a click answered by the cooldown says: the items are fresh, and when a new check can run. */
export function refreshCooldownText(nextRefreshAvailableOn: string | null): string {
  const next = nextRefreshAvailableOn ? new Date(nextRefreshAvailableOn) : null;
  return next && !Number.isNaN(next.getTime())
    ? `Items were checked in the last few minutes. You can check again after ${next.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' })}.`
    : 'Items were checked in the last few minutes.';
}

/** "today at 2:30 AM", "yesterday at 2:30 AM" or "Nov 28 at 2:30 AM", in the viewer's locale, relative to `now`. */
export function formatCheckedAt(iso: string, now: Date): string | null {
  const at = new Date(iso);
  if (Number.isNaN(at.getTime())) return null;
  const time = at.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
  const day = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
  const days = Math.round((day(now) - day(at)) / 86400000);
  if (days === 0) return `today at ${time}`;
  if (days === 1) return `yesterday at ${time}`;
  return `${at.toLocaleDateString(undefined, { month: 'short', day: 'numeric' })} at ${time}`;
}
