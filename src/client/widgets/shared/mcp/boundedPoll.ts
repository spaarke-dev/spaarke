/**
 * One bounded poll for a job a widget waits on (spaarkeai-mcp-bff-api-r3, #4961): the create form's pre-fill and the record card's file read.
 *
 *  - Reads every `intervalMs`, one read at a time, until `onAnswer` says the job ended, `maxAttempts` reads were answered, or `maxWaitMs` passed.
 *  - One read may take `readTimeoutMs`; after that it counts as unanswered and the poll goes on. (A host does not always answer a call the
 *    server refused with 429, so a read without its own limit would use up the whole wait.)
 *  - The MCP route allows 60 calls per caller per minute, over all of the caller's open windows. When the last read got no answer at
 *    `maxWaitMs`, the poll goes on for up to `graceMs` more, so that a full minute's limit can clear, and the next answer settles it.
 *    Seen on DEV 2026-12-31: with five create forms open, every form gave up at 55 s although all five jobs were done.
 */
export const POLL_INTERVAL_MS = 2_000;
export const MAX_POLL_ATTEMPTS = 27;
/** How long a poll waits for a job whose reads are answered. */
export const MAX_POLL_WAIT_MS = 55_000;
/** How long one read may take before the poll goes on without it. */
export const READ_TIMEOUT_MS = 8_000;
/** How much longer it waits while reads get no answer. The whole wait (90 s) stays under `HOST_FILES_TIMEOUT_MS` (95 s) in `useAiPrefill`. */
export const UNANSWERED_GRACE_MS = 35_000;

export interface PollOptions {
  intervalMs?: number;
  maxAttempts?: number;
  maxWaitMs?: number;
  readTimeoutMs?: number;
  graceMs?: number;
}

export interface BoundedPoll<T> {
  /** One read; null (or a rejection) when it got no usable answer. */
  read: () => Promise<T | null>;
  /** An answer; true when the job ended and the poll must stop. */
  onAnswer: (answer: T) => boolean;
  /** The bound was reached first. Called at most once, and never after `onAnswer` returned true or the poll was stopped. */
  onTimeout: () => void;
}

/** Starts the poll (the first read comes after one interval). Returns the function that stops it. */
export function startBoundedPoll<T>(
  { read, onAnswer, onTimeout }: BoundedPoll<T>,
  {
    intervalMs = POLL_INTERVAL_MS,
    maxAttempts = MAX_POLL_ATTEMPTS,
    maxWaitMs = MAX_POLL_WAIT_MS,
    readTimeoutMs = READ_TIMEOUT_MS,
    graceMs = UNANSWERED_GRACE_MS,
  }: PollOptions = {}
): () => void {
  let stopped = false;
  let answered = 0;
  let waitingForAnswer = false; // a read is out, or the last one got no answer
  let late = false;
  let next: ReturnType<typeof setTimeout> | undefined;
  let readLimit: ReturnType<typeof setTimeout> | undefined;

  const stop = () => {
    stopped = true;
    clearTimeout(next);
    clearTimeout(readLimit);
    clearTimeout(bound);
  };
  const timeOut = () => {
    stop();
    onTimeout();
  };

  const poll = async () => {
    waitingForAnswer = true;
    const answer = await Promise.race([
      read().catch(() => null),
      new Promise<null>(resolve => {
        readLimit = setTimeout(() => resolve(null), readTimeoutMs);
      }),
    ]);
    clearTimeout(readLimit);
    if (stopped) return;
    if (answer !== null) {
      waitingForAnswer = false;
      answered += 1;
      if (onAnswer(answer)) {
        stop();
        return;
      }
      if (late || answered >= maxAttempts) {
        timeOut();
        return;
      }
    }
    next = setTimeout(() => void poll(), intervalMs);
  };

  let bound = setTimeout(() => {
    if (!waitingForAnswer) {
      timeOut();
      return;
    }
    late = true;
    bound = setTimeout(timeOut, graceMs);
  }, maxWaitMs);
  next = setTimeout(() => void poll(), intervalMs);
  return stop;
}
