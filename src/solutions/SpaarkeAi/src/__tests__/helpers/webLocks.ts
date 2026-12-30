/** A stand-in for the Web Locks API, which jsdom does not have: exclusive locks, a queue per name, and an abort signal. */
export function installWebLocks(): { heldNames: () => string[]; restore: () => void } {
  const queues = new Map<string, Array<() => void>>();
  const request = (name: string, { signal }: { signal?: AbortSignal }, callback: () => Promise<void>): Promise<void> =>
    new Promise((resolve, reject) => {
      const queue = queues.get(name) ?? [];
      queues.set(name, queue);
      let isRunning = false;
      const next = (): void => {
        queue.splice(queue.indexOf(run), 1);
        if (queue.length === 0) queues.delete(name);
        else queue[0]();
      };
      const run = (): void => {
        isRunning = true;
        void Promise.resolve(callback()).then(() => {
          next();
          resolve();
        }, reject);
      };
      signal?.addEventListener('abort', () => {
        if (isRunning) return; // a lock that is held ends with its callback
        queue.splice(queue.indexOf(run), 1); // it waited, so another one is held
        reject(new DOMException('aborted', 'AbortError'));
      });
      queue.push(run);
      if (queue.length === 1) run();
    });
  const query = async (): Promise<LockManagerSnapshot> => ({
    held: [...queues.keys()].map(name => ({ name })),
    pending: [...queues].flatMap(([name, queue]) => queue.slice(1).map(() => ({ name }))),
  });
  Object.defineProperty(navigator, 'locks', { configurable: true, value: { request, query } });
  return {
    heldNames: () => [...queues.keys()],
    restore: () => void delete (navigator as { locks?: unknown }).locks,
  };
}
