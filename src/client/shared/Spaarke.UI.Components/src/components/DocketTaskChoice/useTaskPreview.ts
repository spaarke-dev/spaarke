/**
 * useTaskPreview - reads what an Action would bring, and holds the Tasks the person leaves out of it (spaarke-rules-engine-r1 task
 * 408b-2). Used by the review card of a suggested Action and by the closing of a Task.
 *
 * Rules held here:
 * - The preview is read when the host first asks, again when the Action asked for changes (after a pause in typing), and again for
 *   another subject. Only the answer to the latest read is taken.
 * - The person's choices outlive a read: a Task that is still there with the same date stays cleared, with its reason.
 * - The choices and their reasons are in this state only. They are gone once nothing is asked for, and are never stored or logged.
 *
 * No React 18-only API.
 */
import * as React from 'react';
import { NO_TASK_CHOICES, keepTaskChoices, type DocketTaskChoices, type DocketTaskPreview } from './taskChoiceModel';

/** The pause after which a changed Action is asked for. */
export const TASK_PREVIEW_PAUSE_MS = 500;

/** What a preview is asked for. A host adds what its request needs; every member but `incomplete` names the read. */
export interface TaskPreviewAsk {
  /** What the person is looking at. Another one is asked about at once. */
  subject: string;
  /** Another value is another Action. */
  action: string;
  /** True while a value is still being typed: the last complete ask of the same subject stands. */
  incomplete: boolean;
}

export interface TaskPreviewState<F> {
  /** The last preview that was read; null before the first, and while nothing is asked for. */
  preview: DocketTaskPreview | null;
  /** True when `preview` is the answer for what is asked now. */
  upToDate: boolean;
  loading: boolean;
  /** Why the latest read gave no preview. */
  failure: F | null;
  /** True when the Tasks were read again for another Action, or when a cleared Task did not stay cleared. */
  changed: boolean;
  /** True when a cleared Task did not stay cleared since the read before, also over a read that failed, unless that read was a quiet one. */
  dropped: boolean;
  choices: DocketTaskChoices;
  setChoices: (choices: DocketTaskChoices) => void;
  /** `quiet`: the host says itself that the Tasks changed. */
  readAgain: (quiet?: boolean) => void;
}

interface Shown {
  read: string;
  action: string;
  preview: DocketTaskPreview;
  changed: boolean;
  dropped: boolean;
}

export function useTaskPreview<A extends TaskPreviewAsk, F extends { ok: false }>(
  /** Reads one preview. Another function reads again. */
  readPreview: (ask: A) => Promise<{ ok: true; value: DocketTaskPreview } | F>,
  asked: A | null,
  /**
   * Whether a read that gives no preview takes the last one and the choices away. Without it, or where it says no, they stay (not up to
   * date). Pass a stable function.
   */
  failureClears?: (failure: F, choices: DocketTaskChoices) => boolean
): TaskPreviewState<F> {
  const [round, setRound] = React.useState(0);
  const [shown, setShown] = React.useState<Shown | null>(null);
  const [failed, setFailed] = React.useState<{ read: string; failure: F } | null>(null);
  const [choices, setChoices] = React.useState<DocketTaskChoices>(NO_TASK_CHOICES);
  const latest = React.useRef({ choices, shown });
  latest.current = { choices, shown };

  // A value that is still being typed is not asked for: the last complete one stands.
  const complete = React.useRef<A | null>(null);
  if (!asked?.incomplete || complete.current?.subject !== asked.subject) complete.current = asked;
  const wanted = complete.current;
  const read = wanted ? JSON.stringify([round, { ...wanted, incomplete: undefined }]) : null;

  const quiet = React.useRef(false);
  /** What was cleared went away with a refused read, and nobody was told. */
  const lost = React.useRef(false);
  const askedFor = React.useRef<string | null>(null);
  React.useEffect(() => {
    // `read` names everything that it holds.
    const ask = complete.current;
    if (!ask || read === null) {
      askedFor.current = null;
      return undefined;
    }
    let latestRead = true;
    const start = async () => {
      const result = await readPreview(ask);
      if (!latestRead) return;
      // The mark is for this answer, whatever it is.
      const quietly = quiet.current;
      quiet.current = false;
      if (!result.ok) {
        if (failureClears?.(result, latest.current.choices)) {
          lost.current = lost.current || (latest.current.choices.size > 0 && !quietly);
          setChoices(NO_TASK_CHOICES);
          setShown(null);
        }
        setFailed({ read, failure: result });
        return;
      }
      const before = latest.current;
      const kept = keepTaskChoices(before.choices, result.value);
      const another = before.shown !== null && before.shown.action !== ask.action;
      const dropped = lost.current || (kept.size < before.choices.size && !quietly);
      lost.current = false;
      setChoices(kept);
      setShown({ read, action: ask.action, preview: result.value, changed: another || dropped, dropped });
    };
    const typed = askedFor.current !== null && askedFor.current !== ask.action;
    askedFor.current = ask.action;
    // Asked for another Action: nobody was told what that takes away.
    if (typed) quiet.current = false;
    if (!typed) void start();
    const pause = typed ? window.setTimeout(() => void start(), TASK_PREVIEW_PAUSE_MS) : undefined;
    return () => {
      latestRead = false;
      window.clearTimeout(pause);
    };
  }, [readPreview, read, failureClears]);

  // Nothing is left to choose, and nothing is kept of it.
  React.useEffect(() => {
    if (read !== null) return;
    lost.current = false;
    setShown(null);
    setChoices(NO_TASK_CHOICES);
  }, [read]);

  const upToDate = shown !== null && shown.read === read;
  const failure = read !== null && !upToDate && failed?.read === read ? failed.failure : null;
  return {
    preview: read === null ? null : (shown?.preview ?? null),
    upToDate,
    loading: read !== null && !upToDate && !failure,
    failure,
    changed: shown?.changed ?? false,
    dropped: shown?.dropped ?? false,
    choices,
    setChoices,
    readAgain: React.useCallback((quietly = false) => {
      quiet.current = quietly;
      setRound(count => count + 1);
    }, []),
  };
}
