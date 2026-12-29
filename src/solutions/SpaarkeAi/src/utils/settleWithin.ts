/**
 * Resolves when `work` settles (whatever its outcome) or after `ms`, whichever is first. Never
 * rejects, and does not cancel `work`: past the limit it simply carries on in the background.
 */
export function settleWithin(work: Promise<unknown>, ms: number): Promise<void> {
  return new Promise<void>(resolve => {
    const timer = setTimeout(resolve, ms);
    const done = (): void => {
      clearTimeout(timer);
      resolve();
    };
    work.then(done, done);
  });
}
