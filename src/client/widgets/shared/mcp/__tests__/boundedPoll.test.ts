/**
 * The bounded poll shared by the create form and the record card (#4961). Fake timers; the default bounds are the ones the widgets ship.
 */
import { startBoundedPoll } from '../boundedPoll';

type Answer = 'running' | 'done';
const never = () => new Promise<Answer | null>(() => undefined);

/** `at(ms)` gives what a read started at that time does. */
function start(at: (ms: number) => Promise<Answer | null>) {
  const begun = Date.now();
  const elapsed = () => Date.now() - begun;
  const reads: number[] = [];
  const ended: Array<[string, number]> = [];
  const stop = startBoundedPoll<Answer>({
    read: () => {
      reads.push(elapsed());
      return at(elapsed());
    },
    onAnswer: a => {
      if (a === 'done') ended.push(['done', elapsed()]);
      return a === 'done';
    },
    onTimeout: () => ended.push(['timeout', elapsed()]),
  });
  return { reads, ended, stop };
}

async function advance(ms: number) {
  for (let t = 0; t < ms; t += 500) {
    jest.advanceTimersByTime(500);
    for (let i = 0; i < 5; i += 1) await Promise.resolve();
  }
}

beforeEach(() => jest.useFakeTimers());
afterEach(() => jest.useRealTimers());

it('Poll_ReadsRefusedUntilTheMinuteLimitClears_StillGetsTheResult', async () => {
  // The DEV burst: answered for 20 s, then no answer until the minute's calls had expired.
  const p = start(ms => (ms < 20_000 ? Promise.resolve('running') : ms < 65_000 ? never() : Promise.resolve('done')));
  await advance(100_000);
  expect(p.ended).toHaveLength(1);
  expect(p.ended[0][0]).toBe('done');
  expect(p.ended[0][1]).toBeLessThan(80_000);
});

it('Poll_RefusalsAnsweredAtOnceWithAnError_DoNotUseUpTheAttempts', async () => {
  const p = start(ms => Promise.resolve(ms < 65_000 ? null : 'done'));
  await advance(100_000);
  expect(p.ended.map(e => e[0])).toEqual(['done']);
});

it('Poll_NoAnswerEver_EndsOnceAt90Seconds', async () => {
  const p = start(never);
  await advance(150_000);
  expect(p.ended).toEqual([['timeout', 90_000]]);
});

it('Poll_JobStillRunningWithAnsweredReads_EndsAt55Seconds', async () => {
  const p = start(() => Promise.resolve('running'));
  await advance(150_000);
  expect(p.ended).toHaveLength(1);
  expect(p.ended[0][0]).toBe('timeout');
  expect(p.ended[0][1]).toBeLessThanOrEqual(55_000);
});

it('Poll_FirstAnswerAfterTheBoundSaysStillRunning_EndsThen', async () => {
  const p = start(ms => (ms < 60_000 ? never() : Promise.resolve('running')));
  await advance(150_000);
  expect(p.ended).toHaveLength(1);
  expect(p.ended[0][0]).toBe('timeout');
  expect(p.ended[0][1]).toBeLessThan(75_000);
});

it('Poll_ReadRejects_GoesOn', async () => {
  const p = start(ms => (ms < 5_000 ? Promise.reject(new Error('host')) : Promise.resolve('done')));
  await advance(10_000);
  expect(p.ended.map(e => e[0])).toEqual(['done']);
});

it('Poll_Stopped_ReadsNoMoreAndReportsNothing', async () => {
  const p = start(never);
  await advance(30_000);
  p.stop();
  const reads = p.reads.length;
  await advance(100_000);
  expect(p.reads).toHaveLength(reads);
  expect(p.ended).toEqual([]);
});
