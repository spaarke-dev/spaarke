/**
 * useDocumentProfile — following a Generate Profile job to its end (spaarkeai-word-add-in-r1 task 137, GitHub #1090).
 *
 * Before: after the 202 the hook re-read the document ONCE, at once, which landed before the queued job had started, so
 * the pane showed the status from before the click (Failed, say) and never read again. Now it polls every
 * PROFILE_POLL_INTERVAL_MS, up to PROFILE_POLL_CAP_MS, and stops on unmount or a document change. The server writes
 * Pending before it answers 202 (contract tests: OfficeGenerateProfilePendingContractTests), so no read here returns the old
 * status as this request's result.
 *
 * Issue #3136: what it polls is THIS click's job, `GET /api/office/jobs/{jobId}` with the id from the 202, not the document's
 * status (every profile job writes that, so an earlier job's Completed ended the wait). The document is read once, when the
 * job says Completed. Which job is followed is pinned in useDocumentProfile.jobIdentity.test.tsx.
 *
 * Fake timers drive the clock; the network is the mocked apiClient, as in DocumentProfileSection.test.tsx.
 */

import { act, renderHook } from '@testing-library/react';
import { apiClient, ApiClientError } from '@shared/services';
import { PROFILE_POLL_CAP_MS, PROFILE_POLL_INTERVAL_MS, useDocumentProfile } from '../useDocumentProfile';

jest.mock('@shared/services', () => {
  const actual = jest.requireActual('@shared/services');
  return {
    ...actual,
    apiClient: {
      get: jest.fn(),
      post: jest.fn(),
      put: jest.fn(),
      delete: jest.fn(),
      uploadFile: jest.fn(),
      configure: jest.fn(),
    },
  };
});

const mockGet = apiClient.get as jest.Mock;
const mockPost = apiClient.post as jest.Mock;

const DOC = '11111111-1111-1111-1111-111111111111';
const OTHER_DOC = '22222222-2222-2222-2222-222222222222';

const FAILED = 100000004;
const PENDING = 100000001;
const COMPLETED = 100000002;

const JOB = '99999999-9999-9999-9999-999999999999';
const accepted = { documentId: DOC, jobId: JOB };
const JOB_ROUTE = `/api/office/jobs/${JOB}`;
const job = (status: string) => ({ status });

/**
 * The mocked client answers the job route from the queue `jobs` (the last answer repeats) and a document read from `docs`
 * (the last answer repeats), recording nothing else: tests count `mockGet` calls.
 */
function answer(jobs: Array<unknown | Error>, docs: Array<unknown | Error>) {
  const nextJob = () => (jobs.length > 1 ? jobs.shift()! : jobs[0]);
  const nextDoc = () => (docs.length > 1 ? docs.shift()! : docs[0]);
  mockGet.mockImplementation(async (url: string) => {
    const result = url === JOB_ROUTE ? nextJob() : nextDoc();
    if (result instanceof Error) {
      throw result;
    }
    return result;
  });
}

const read = (summaryStatus: number, extra: Record<string, unknown> = {}) => ({ data: { summaryStatus, ...extra } });
const completedRead = () =>
  read(COMPLETED, { summary: 'The new summary.', tldr: 'New TL;DR.', keywords: 'a, b', documentType: 'NDA' });

/** Lets the pending promise chain settle, then moves the fake clock. */
async function advance(ms: number) {
  await act(async () => {
    await jest.advanceTimersByTimeAsync(ms);
  });
}

async function settle() {
  await act(async () => {
    await Promise.resolve();
  });
}

describe('useDocumentProfile — following a Generate Profile job (task 137, #1090; issue #3136)', () => {
  beforeEach(() => {
    jest.useFakeTimers();
    mockGet.mockReset();
    mockPost.mockReset();
  });

  afterEach(() => {
    jest.useRealTimers();
  });

  /** The document reads Failed (the status from before the click); then `jobs` and `docs` answer as `answer` says. */
  async function renderOnAFailedDocument(documentId = DOC) {
    mockGet.mockResolvedValueOnce(read(FAILED)); // the first read: the status from before the click
    const view = renderHook(({ id }: { id: string }) => useDocumentProfile(id), { initialProps: { id: documentId } });
    await settle();
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Failed' });
    return view;
  }

  async function click(view: Awaited<ReturnType<typeof renderOnAFailedDocument>>) {
    await act(async () => {
      await view.result.current.generateProfile();
    });
  }

  it('after a 202 on a Failed document shows Pending, polls the job, and ends on the job’s own Completed with one document read', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer([job('Queued'), job('Running'), job('Completed')], [completedRead()]);

    await click(view);

    // 202: Pending at once, and no read yet — the old status is never shown as this request's result.
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });
    expect(mockGet).toHaveBeenCalledTimes(1);

    await advance(PROFILE_POLL_INTERVAL_MS);
    expect(mockGet).toHaveBeenLastCalledWith(JOB_ROUTE);
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });

    await advance(PROFILE_POLL_INTERVAL_MS);
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });
    expect(mockGet).toHaveBeenCalledTimes(3);

    await advance(PROFILE_POLL_INTERVAL_MS); // the job says Completed, then the profile is read once
    expect(mockGet).toHaveBeenCalledTimes(5);
    expect(mockGet).toHaveBeenLastCalledWith(`/api/v1/documents/${DOC}`);
    expect(view.result.current.outcome).toMatchObject({ kind: 'completed', summary: 'The new summary.' });
  });

  it('stops polling once the job is terminal', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer([job('Completed')], [completedRead()]);

    await click(view);
    await advance(PROFILE_POLL_INTERVAL_MS);
    expect(view.result.current.outcome.kind).toBe('completed');

    await advance(PROFILE_POLL_CAP_MS);
    expect(mockGet).toHaveBeenCalledTimes(3); // the first read, the job read, the profile read
  });

  it('a job that failed ends the wait with Failed, and stops', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer([job('Running'), job('Failed')], [read(FAILED)]);

    await click(view);
    await advance(PROFILE_POLL_INTERVAL_MS);
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });
    await advance(PROFILE_POLL_INTERVAL_MS);
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Failed' });

    await advance(PROFILE_POLL_CAP_MS);
    expect(mockGet).toHaveBeenCalledTimes(3);
    expect(view.result.current.waitTimedOut).toBe(false);
  });

  it('a job that is not this caller’s (403) ends the wait with Failed, and stops', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer(
      [new ApiClientError({ type: 'about:blank', title: 'Forbidden', status: 403, detail: 'Not your job.' })],
      [read(PENDING)]
    );

    await click(view);
    await advance(PROFILE_POLL_INTERVAL_MS);

    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Failed' });
    const reads = mockGet.mock.calls.length;
    await advance(PROFILE_POLL_CAP_MS);
    expect(mockGet).toHaveBeenCalledTimes(reads); // it stopped
  });

  // A new pane can meet an old BFF that records no row for the job it names.
  it('a job with no row (404) is not a failure: stops following, keeps Pending, and says it is taking longer', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer(
      [new ApiClientError({ type: 'about:blank', title: 'Not Found', status: 404, detail: 'Job not found.' })],
      [read(PENDING)]
    );

    await click(view);
    await advance(PROFILE_POLL_INTERVAL_MS);

    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' }); // not Failed
    expect(view.result.current.waitTimedOut).toBe(true);
    const reads = mockGet.mock.calls.length;
    await advance(PROFILE_POLL_CAP_MS);
    expect(mockGet).toHaveBeenCalledTimes(reads); // it stopped
  });

  it('a 404 on the job leaves a later Refresh free to show what the document says', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer(
      [new ApiClientError({ type: 'about:blank', title: 'Not Found', status: 404, detail: 'Job not found.' })],
      [completedRead()]
    );
    await click(view);
    await advance(PROFILE_POLL_INTERVAL_MS);

    act(() => view.result.current.refetch());
    await settle();

    expect(view.result.current.outcome).toMatchObject({ kind: 'completed', summary: 'The new summary.' });
    expect(view.result.current.waitTimedOut).toBe(false);
  });

  // The job said Completed, but another job started after it and the document is Pending again.
  it('when the job completed but the document reads Pending (another job started), keeps Pending and says it is taking longer', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer([job('Completed')], [read(PENDING)]);

    await click(view);
    await advance(PROFILE_POLL_INTERVAL_MS);

    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });
    expect(view.result.current.waitTimedOut).toBe(true);
    const reads = mockGet.mock.calls.length;
    await advance(PROFILE_POLL_CAP_MS);
    expect(mockGet).toHaveBeenCalledTimes(reads); // it stopped
  });

  it('gives up at the cap, leaves the last status (Pending) on screen, and never shows Completed without a Completed job', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer([job('Running')], [read(PENDING)]); // the job never finishes

    await click(view);
    await advance(PROFILE_POLL_CAP_MS + PROFILE_POLL_INTERVAL_MS);

    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });
    const readsAtTheCap = mockGet.mock.calls.length;
    expect(readsAtTheCap).toBeGreaterThan(10); // it did keep reading
    expect(readsAtTheCap).toBeLessThanOrEqual(1 + PROFILE_POLL_CAP_MS / PROFILE_POLL_INTERVAL_MS + 1);

    await advance(PROFILE_POLL_CAP_MS); // and then it stopped
    expect(mockGet).toHaveBeenCalledTimes(readsAtTheCap);
    expect(view.result.current.outcome.kind).not.toBe('completed');
  });

  it('a job that never leaves Queued ends with the existing timeout hint, not a failure', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer([job('Queued')], [read(PENDING)]);

    await click(view);
    await advance(PROFILE_POLL_CAP_MS + PROFILE_POLL_INTERVAL_MS);

    expect(view.result.current.waitTimedOut).toBe(true);
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });
  });

  it('keeps Pending through a failed re-read of the job and carries on', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer([new Error('network down'), job('Completed')], [completedRead()]);

    await click(view);
    await advance(PROFILE_POLL_INTERVAL_MS);
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' }); // not an error, not Completed

    await advance(PROFILE_POLL_INTERVAL_MS);
    expect(view.result.current.outcome.kind).toBe('completed');
  });

  it('keeps Pending, and says it is taking longer, when the job completed but the profile cannot be read', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer([job('Completed')], [new Error('network down')]);

    await click(view);
    await advance(PROFILE_POLL_INTERVAL_MS);

    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });
    expect(view.result.current.waitTimedOut).toBe(true);
  });

  it('stops reading when the pane unmounts', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer([job('Running')], [read(PENDING)]);

    await click(view);
    await advance(PROFILE_POLL_INTERVAL_MS);
    const reads = mockGet.mock.calls.length;

    view.unmount();
    await advance(PROFILE_POLL_CAP_MS);

    expect(mockGet).toHaveBeenCalledTimes(reads);
  });

  it('stops polling the old document’s job when the document changes, and does not resume if it comes back', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer([job('Running')], [read(PENDING)]);

    await click(view);
    await advance(PROFILE_POLL_INTERVAL_MS);
    mockGet.mockClear();

    view.rerender({ id: OTHER_DOC });
    await settle();
    expect(mockGet).toHaveBeenCalledTimes(1); // the new document's own first read
    expect(mockGet).toHaveBeenLastCalledWith(`/api/v1/documents/${OTHER_DOC}`);

    await advance(PROFILE_POLL_CAP_MS);
    expect(mockGet).toHaveBeenCalledTimes(1); // nothing polls: the wait for the first document ended

    view.rerender({ id: DOC });
    await settle();
    mockGet.mockClear();
    await advance(PROFILE_POLL_CAP_MS);
    expect(mockGet).not.toHaveBeenCalled(); // back on the first document: only its first read, no resumed wait
  });

  it('a refused Generate Profile (4xx) does not start polling', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockRejectedValueOnce(
      new ApiClientError({ type: 'about:blank', title: 'Forbidden', status: 403, detail: 'No write access.' })
    );

    let acceptedByServer: boolean | undefined;
    await act(async () => {
      acceptedByServer = await view.result.current.generateProfile();
    });
    await advance(PROFILE_POLL_CAP_MS);

    expect(acceptedByServer).toBe(false);
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Failed' }); // untouched
    expect(mockGet).toHaveBeenCalledTimes(1); // the first read only
  });

  it('a second Generate Profile restarts the wait with a fresh cap', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValue(accepted);
    answer([job('Running')], [read(PENDING)]);

    await click(view);
    await advance(PROFILE_POLL_CAP_MS - PROFILE_POLL_INTERVAL_MS); // nearly at the first cap

    await click(view);
    mockGet.mockClear();
    await advance(PROFILE_POLL_CAP_MS / 2);

    expect(mockGet.mock.calls.length).toBeGreaterThan(5); // still reading, well past where the first wait would have ended
  });

  it('flags waitTimedOut only at the cap while Pending, and a re-read, a new request or a document change clears it', async () => {
    const view = await renderOnAFailedDocument();
    expect(view.result.current.waitTimedOut).toBe(false);
    mockPost.mockResolvedValue(accepted);
    answer([job('Running')], [read(PENDING)]);

    await click(view);
    await advance(PROFILE_POLL_CAP_MS - PROFILE_POLL_INTERVAL_MS * 2);
    expect(view.result.current.waitTimedOut).toBe(false);

    await advance(PROFILE_POLL_INTERVAL_MS * 3);
    expect(view.result.current.waitTimedOut).toBe(true);
    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });

    act(() => view.result.current.refetch()); // Refresh
    await settle();
    expect(view.result.current.waitTimedOut).toBe(false);

    await click(view); // a new request starts a new wait
    await advance(PROFILE_POLL_CAP_MS + PROFILE_POLL_INTERVAL_MS);
    expect(view.result.current.waitTimedOut).toBe(true);

    view.rerender({ id: OTHER_DOC });
    await settle();
    expect(view.result.current.waitTimedOut).toBe(false);
  });

  it('never flags waitTimedOut when the job finishes before the cap', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce(accepted);
    answer([job('Completed')], [completedRead()]);

    await click(view);
    await advance(PROFILE_POLL_CAP_MS * 2);

    expect(view.result.current.outcome.kind).toBe('completed');
    expect(view.result.current.waitTimedOut).toBe(false);
  });

  it('a 202 that names no job cannot be followed: Pending, and the “taking longer” hint, with no polling', async () => {
    const view = await renderOnAFailedDocument();
    mockPost.mockResolvedValueOnce({ documentId: DOC });
    mockGet.mockClear();

    await click(view);
    await advance(PROFILE_POLL_CAP_MS);

    expect(view.result.current.outcome).toEqual({ kind: 'status', status: 'Pending' });
    expect(view.result.current.waitTimedOut).toBe(true);
    expect(mockGet).not.toHaveBeenCalled();
  });

  it('a 202 that arrives after the user moved to another document changes nothing on screen and starts no wait', async () => {
    const view = await renderOnAFailedDocument();
    let resolvePost: (value: unknown) => void = () => {
      throw new Error('resolvePost called before it was assigned');
    };
    mockPost.mockImplementationOnce(
      () =>
        new Promise(resolve => {
          resolvePost = resolve;
        })
    );

    let request: Promise<boolean> = Promise.resolve(false);
    act(() => {
      request = view.result.current.generateProfile(); // the request for DOC is in flight
    });

    mockGet.mockResolvedValueOnce(completedRead()); // the other document's own first read
    view.rerender({ id: OTHER_DOC });
    await settle();
    expect(view.result.current.outcome.kind).toBe('completed');

    await act(async () => {
      resolvePost(accepted);
      await request;
    });

    expect(view.result.current.outcome.kind).toBe('completed'); // not "Pending": that is DOC's job, not this document's
    mockGet.mockClear();
    await advance(PROFILE_POLL_CAP_MS);
    expect(mockGet).not.toHaveBeenCalled();
  });
});
